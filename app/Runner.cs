using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace ClashGuard
{
    /// <summary>One of the repo's PowerShell scripts, as the tray runs it.</summary>
    sealed class ScriptAction
    {
        public string Key;
        public string Title;
        public string Script;
        public string Command;  // instead of Script: a PowerShell command line (e.g. winget)
        public string Args = "";
        public bool Elevated;
        public string Running;
        public string Success;
        public string Failure;
        public bool ParseTests;
        public bool MustNotInterrupt; // touches the firewall: never let the user close mid-run

        static string RepoScript(string name)
        {
            return Paths.ScriptsDir == null ? null : Path.Combine(Paths.ScriptsDir, name);
        }

        /// <summary>PowerShell single-quoted literal.</summary>
        public static string Quote(string s) { return "'" + s.Replace("'", "''") + "'"; }

        public static ScriptAction InstallProfile(string profilePath)
        {
            return new ScriptAction
            {
                Key = "install-profile", Title = "写入 Clash Verge 配置", Script = RepoScript("install_profile.ps1"),
                Args = "-ProfilePath " + Quote(profilePath),
                Running = "正在把配置写进 Clash Verge（设为当前配置，打开 TUN 和开机自启）…",
                Success = "配置已写入 Clash Verge。",
                Failure = "写入失败，看下面日志里的报错。",
            };
        }

        public static ScriptAction Disruptive()
        {
            return new ScriptAction
            {
                Key = "disruptive", Title = "破坏性验收 9-11", Script = RepoScript("disruptive.ps1"),
                Elevated = true, MustNotInterrupt = true, ParseTests = true,
                Running = "正在跑验收 9-11：模拟出口挂掉、停代理服务、退出界面。期间会短暂断网，每步自动恢复，大约 2-5 分钟…",
                Success = "验收 9-11 通过：出口挂掉、服务停掉时都不会漏出真实 IP。",
                Failure = "有项目没通过。看日志里的 restored= 行：如果网没恢复，按「断网了怎么办」处理。",
            };
        }

        public static ScriptAction InstallClashVerge()
        {
            return new ScriptAction
            {
                Key = "winget-clash-verge", Title = "安装 Clash Verge Rev",
                Command = "winget install --id ClashVergeRev.ClashVergeRev -e --accept-package-agreements --accept-source-agreements",
                Running = "正在用 winget 下载安装 Clash Verge Rev（需要能访问 GitHub；可能会弹 UAC）…",
                Success = "Clash Verge Rev 已安装。",
                Failure = "安装没成功。可以点「打开下载页」手动下载 x64-setup.exe 安装。",
            };
        }

        public static ScriptAction Off()
        {
            return new ScriptAction
            {
                Key = "off", Title = "关闭断网保护", Script = Paths.OffScript, Elevated = true, MustNotInterrupt = true,
                Running = "正在关闭断网保护，删除 ClashGuard 的过滤规则…",
                Success = "已关闭。ClashGuard 的过滤规则已删除，Clash Verge 照常可用。\n注意：现在代理一挂，程序会直接用真实 IP 上网。点错了的话，点下面的「重新开启保护」。",
                Failure = "关闭没有完成，看日志里的 FAIL 行。还是断网的话，按「断网了怎么办」处理。",
            };
        }

        /// <param name="mode">auto, chain or direct (acceptance test 2 checks the profile matches)</param>
        public static ScriptAction On(string mode = "auto")
        {
            return new ScriptAction
            {
                Key = "on", Title = "开启断网保护",
                Script = RepoScript("deploy.ps1"),
                Args = "-Mode " + mode, Elevated = true, MustNotInterrupt = true, ParseTests = true,
                Running = "正在开启断网保护（备份 → 写入过滤规则 → 验收 1-8、12），大约 1-2 分钟…",
                Success = "断网保护已开启，验收全部通过。",
                Failure = "没有全部成功。看下面标红的项和日志里的 FAIL 行。\n如果只是验收没过，保护本身可能已经开着。",
            };
        }

        public static ScriptAction Restore()
        {
            return new ScriptAction
            {
                Key = "restore", Title = "恢复到部署前", Script = Paths.RestoreScript, Elevated = true, MustNotInterrupt = true,
                Running = "正在恢复到部署前的状态…",
                Success = "已恢复到部署前。ClashGuard 的过滤规则和自愈任务都已移除。",
                Failure = "恢复没有完成。看日志里的 FAIL 行；断网的话按「断网了怎么办」处理。",
            };
        }

        public static ScriptAction Acceptance()
        {
            return new ScriptAction
            {
                Key = "acceptance", Title = "运行验收 1-8、12",
                Script = RepoScript("acceptance.ps1"),
                Args = "-Mode auto", Elevated = false, ParseTests = true,
                Running = "正在运行验收 1-8、12（不会断网），大约 30-60 秒…",
                Success = "验收 1-8、12 全部通过。",
                Failure = "有验收没通过，看下面标红的项。",
            };
        }
    }

    sealed class TestResult
    {
        public int Number;
        public string State;
        public string Detail;
    }

    /// <summary>
    /// Runs a script in a hidden PowerShell (elevated through UAC when needed) and
    /// tails its output. The child writes to a UTF-8 file, so this works across the
    /// elevation boundary and never depends on console code pages.
    /// </summary>
    sealed class RunnerForm : Form
    {
        static readonly Dictionary<int, string> TestNames = new Dictionary<int, string>
        {
            { 1, "Clash Verge 设置：规则模式、TUN、开机自启、IPv6 关" },
            { 2, "兜底规则走海外组，出口是住宅（或直连跳板）" },
            { 3, "国内网站不走代理" },
            { 4, "多个海外查询源看到同一个海外 IP" },
            { 5, "DNS 不泄漏（fake-ip、无 AAAA、DoH 走海外）" },
            { 6, "直接访问 1.1.1.1 也走海外出口" },
            { 7, "断网保护安装日志没有失败" },
            { 8, "WFP 过滤规则都在、绕过 TUN 的连接被拦、自愈任务都在" },
            { 9, "出口挂掉时海外失败、不会绕过代理" },
            { 10, "停掉代理服务后普通程序被拦" },
            { 11, "退出 Clash Verge 界面不泄漏" },
            { 12, "海外 UDP（WebRTC、QUIC）不漏真实 IP" },
        };

        public static string TestName(int n)
        {
            string name;
            return TestNames.TryGetValue(n, out name) ? name : "";
        }

        readonly ScriptAction _action;
        readonly Panel _header;
        readonly MarkBox _mark;
        readonly Label _title, _status;
        readonly BusyBar _bar;
        readonly TextBox _log;
        readonly Card _testsCard;
        readonly EntryList _tests;
        readonly Label _testsTitle;
        readonly FlatButton _close;
        readonly FlatButton _diag;
        readonly FlatButton _followUp;
        readonly Timer _timer;
        bool _preview;
        readonly StringBuilder _all = new StringBuilder();
        readonly Decoder _decoder = new UTF8Encoding(false).GetDecoder();
        Process _proc;
        string _logPath;
        long _pos;
        bool _running;

        /// <summary>Exit code, or null when the user cancelled UAC / it never started.</summary>
        public int? ExitCode { get; private set; }
        bool _done;
        /// <summary>Not finished yet (also before the script starts).</summary>
        public bool Busy { get { return !_done; } }
        public ScriptAction Action { get { return _action; } }
        /// <summary>The close button's text (inside the main window it goes back to the page before).</summary>
        public string CloseText { set { _close.Text = value; } }
        public event Action<RunnerForm> Finished;
        public Action ExportDiagnostics;
        /// <summary>Optional next step offered after success (e.g. turn protection back on after "off").</summary>
        public string FollowUpText;
        public Action FollowUp;

        public RunnerForm(ScriptAction action)
        {
            _action = action;
            Text = "ClashGuard · " + action.Title;
            Theme.Window(this);
            StartPosition = FormStartPosition.CenterScreen;
            // Tall enough for all 12 results above the log; smaller screens get what fits.
            ClientSize = Ui.Size(720, 900);
            MinimumSize = Ui.Size(520, 420);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            if (Height > wa.Height - Ui.Px(20)) Height = Math.Max(MinimumSize.Height, wa.Height - Ui.Px(20));

            // header: what runs, and how it is going
            _header = new Panel { Dock = DockStyle.Top, BackColor = Theme.Rail, Height = Ui.Px(76) };
            _mark = new MarkBox { Location = new Point(Ui.Px(20), Ui.Px(18)), Size = Ui.Size(28, 28) };
            _title = new Label { Text = action.Title, AutoSize = true, Font = Theme.H2, Location = new Point(Ui.Px(62), Ui.Px(16)) };
            _status = new Label { Text = action.Running, AutoSize = true, ForeColor = Theme.Muted, UseMnemonic = false };
            _header.Controls.Add(_mark);
            _header.Controls.Add(_title);
            _header.Controls.Add(_status);
            _bar = new BusyBar { Dock = DockStyle.Top };

            // body: test results (when the script runs acceptance), then the log
            var body = new Panel { Dock = DockStyle.Fill, Padding = Ui.Pad(16, 14, 16, 4) };
            _testsCard = new Card { Dock = DockStyle.Top, Padding = Ui.Pad(8, 34, 8, 6), Visible = false };
            _testsTitle = new Label { Text = "验收结果", AutoSize = true, Font = Theme.Strong, Location = new Point(Ui.Px(14), Ui.Px(10)) };
            _tests = new EntryList(Ui.Px(400), 4) { Dock = DockStyle.Fill, Margin = Padding.Empty };
            _tests.ItemHeight = Ui.Px(40);
            _tests.Describe = o =>
            {
                var t = (TestResult)o;
                string name;
                if (!TestNames.TryGetValue(t.Number, out name)) name = "";
                return new EntryRow
                {
                    Title = t.Number + ".  " + name, Detail = t.Detail,
                    Badge = t.State == "PASS" ? "通过" : t.State == "FAIL" ? "失败" : "跳过",
                    BadgeMark = t.State == "PASS" ? Mark.Ok : t.State == "FAIL" ? Mark.Fail : Mark.None,
                    Dim = t.State == "SKIP",
                };
            };
            _testsCard.Controls.Add(_tests);
            _testsCard.Controls.Add(_testsTitle);
            var gap = new Panel { Dock = DockStyle.Top, Height = Ui.Px(12), Visible = false };
            _testsCard.VisibleChanged += (s, e) => gap.Visible = _testsCard.Visible;
            var logCard = new Card { Dock = DockStyle.Fill, Padding = Ui.Pad(12, 34, 6, 8) };
            logCard.Controls.Add(new Label { Text = "运行日志", AutoSize = true, Font = Theme.Strong, Location = new Point(Ui.Px(14), Ui.Px(10)) });
            _log = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true,
                Font = new Font("Consolas", 9f), BackColor = Theme.Surface, ForeColor = Theme.Text2, BorderStyle = BorderStyle.None,
                TabStop = false, // focus would select the whole log
            };
            Theme.DarkScroll(_log);
            _tests.TabStop = false;
            logCard.Controls.Add(_log);
            body.Controls.Add(logCard);
            body.Controls.Add(gap);
            body.Controls.Add(_testsCard);

            // footer
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = Ui.Px(58), Padding = Ui.Pad(16, 12, 8, 12),
            };
            _close = new FlatButton("关闭") { Enabled = !action.MustNotInterrupt };
            _close.Click += (s, e) => Close();
            _diag = new FlatButton("导出诊断包", ButtonKind.Secondary, Theme.GlyphPackage) { Visible = false };
            _diag.Click += (s, e) => { if (ExportDiagnostics != null) ExportDiagnostics(); };
            _followUp = new FlatButton("", ButtonKind.Primary) { Visible = false };
            _followUp.Click += (s, e) =>
            {
                Action next = FollowUp;
                Close(); // the tray allows one runner at a time, so close this one first
                if (next != null) next();
            };
            buttons.Controls.Add(_close);
            buttons.Controls.Add(_followUp);
            buttons.Controls.Add(_diag);

            Controls.Add(body);
            Controls.Add(_bar);
            Controls.Add(_header);
            Controls.Add(buttons);
            _mark.Spin = true;
            LayoutHeader();

            _timer = new Timer { Interval = 300 };
            _timer.Tick += (s, e) => Pump();
        }

        void LayoutHeader()
        {
            int x = Ui.Px(62);
            _status.MaximumSize = new Size(Math.Max(Ui.Px(200), _header.Width - x - Ui.Px(20)), 0);
            _status.Location = new Point(x, _title.Bottom + Ui.Px(4));
            _header.Height = Math.Max(Ui.Px(76), _status.Bottom + Ui.Px(16));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_header != null) LayoutHeader();
            if (_testsCard != null && _testsCard.Visible) FitTests();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_testsCard.Visible) FitTests(); // results shown before the window had its final size
            if (_preview) return;
            _bar.Start();
            Start();
        }

        /// <summary>ClashGuard.exe --preview-run: the window with sample output, nothing runs.</summary>
        public static RunnerForm Preview(string state)
        {
            ScriptAction a = state == "off" ? ScriptAction.Off() : ScriptAction.Acceptance();
            var f = new RunnerForm(a) { _preview = true };
            string log = "> acceptance.ps1 -Mode auto\r\nTEST 1 PASS mode=rule tun=on autostart=on ipv6=off\r\nTEST 2 PASS mode=chain group=海外出口 inUse=住宅SOCKS5\r\n" +
                         "TEST 3 PASS myip=CN log=loyalsoldier-direct -> DIRECT\r\nTEST 4 " + (state == "fail" ? "FAIL ipify=timeout" : "PASS country=US") + "\r\n" +
                         "TEST 5 PASS fake-ip aaaa=none doh=海外出口\r\nTEST 6 PASS loc=US\r\nTEST 7 PASS\r\nTEST 8 PASS rules=12 watchdog=ok\r\n" +
                         "TEST 12 PASS domestic=3/3 tun=timeout tun=timeout tun-ip=timeout bypass=timeout ipv6=no-ipv6 chromePolicy=disable_non_proxied_udp\r\n" +
                         "TEST 9 SKIP not run\r\nTEST 10 SKIP not run\r\nTEST 11 SKIP not run\r\n";
            if (state == "running")
            {
                f._log.Text = log.Substring(0, log.IndexOf("TEST 4", StringComparison.Ordinal));
                f._bar.Start();
                return f;
            }
            f._all.Append(log);
            f._log.Text = log;
            f.Finish(state == "fail" ? 1 : 0);
            return f;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_running && _action.MustNotInterrupt)
            {
                e.Cancel = true;
                Dialog.Show(this, "脚本还在改断网保护的规则，中途停下可能导致断网。请等它跑完。", "ClashGuard",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            _timer.Dispose();
            if (_proc != null) _proc.Dispose();
            base.OnFormClosed(e);
        }

        static string Quote(string s) { return ScriptAction.Quote(s); }

        void Start()
        {
            bool isCommand = !string.IsNullOrEmpty(_action.Command);
            if (!isCommand && (string.IsNullOrEmpty(_action.Script) || !File.Exists(_action.Script)))
            {
                Done(null, "找不到脚本：" + (_action.Script ?? "scripts\\ 目录") + "\n请从完整的发布包（含 scripts 文件夹）运行 ClashGuard.exe。", false);
                return;
            }
            _logPath = Path.Combine(Paths.RunsDir, "run-" + _action.Key + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
            File.WriteAllText(_logPath, "", new UTF8Encoding(false));

            // The script itself runs in its own "powershell -File" process, exactly as the
            // README tells people to run it by hand: a try/catch around "& script" here
            // would turn its non-terminating errors into terminating ones. This outer shell
            // only copies the output into a UTF-8 log the tray can tail.
            string wrapper =
                "$ErrorActionPreference = 'Continue'\n" +
                "try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }\n" +
                "$log = " + Quote(_logPath) + "\n" +
                "$enc = New-Object System.Text.UTF8Encoding($false)\n" +
                "function W([string]$s) { try { [IO.File]::AppendAllText($log, $s + \"`r`n\", $enc) } catch { } }\n" +
                "W ('> ' + " + Quote(isCommand ? _action.Command : _action.Script) + ")\n" +
                "$global:LASTEXITCODE = 1\n" +
                (isCommand
                    ? "& { " + _action.Command + " } 2>&1 | ForEach-Object { W ([string]$_) }\n"
                    : "& " + Quote(Paths.PowerShellExe) + " -NoProfile -NonInteractive -ExecutionPolicy Bypass -File " +
                      Quote(_action.Script) + " " + _action.Args + " 2>&1 | ForEach-Object { W ([string]$_) }\n") +
                "$code = $LASTEXITCODE\n" +
                "if ($null -eq $code) { $code = 1 }\n" +
                "W ('__CLASHGUARD_EXIT__ ' + $code)\n" +
                "exit $code\n";
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(wrapper));

            var psi = new ProcessStartInfo(Paths.PowerShellExe,
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + encoded)
            {
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = isCommand ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : Path.GetDirectoryName(_action.Script),
            };
            if (_action.Elevated) psi.Verb = "runas";

            try
            {
                _proc = Process.Start(psi);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                Done(null, "已取消（没有在管理员确认窗口里点「是」）。", false);
                return;
            }
            catch (Exception ex)
            {
                Done(null, "启动失败：" + ex.Message, false);
                return;
            }
            App.Log("run " + _action.Key + " pid=" + (_proc == null ? "?" : _proc.Id.ToString()) + " log=" + _logPath);
            _running = true;
            _timer.Start();
        }

        void Pump()
        {
            ReadNew();
            if (_proc != null && _proc.HasExited)
            {
                _timer.Stop();
                ReadNew();
                int code;
                try { code = _proc.ExitCode; }
                catch { code = SentinelCode(); }
                Finish(code);
            }
        }

        void ReadNew()
        {
            if (_logPath == null || !File.Exists(_logPath)) return;
            try
            {
                using (var fs = new FileStream(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length <= _pos) return;
                    fs.Seek(_pos, SeekOrigin.Begin);
                    var buf = new byte[fs.Length - _pos];
                    int n = fs.Read(buf, 0, buf.Length);
                    _pos += n;
                    var chars = new char[_decoder.GetCharCount(buf, 0, n)];
                    _decoder.GetChars(buf, 0, n, chars, 0);
                    string text = new string(chars);
                    _all.Append(text);
                    string shown = Regex.Replace(text, @"__CLASHGUARD_EXIT__ -?\d+\r?\n?", "");
                    if (shown.Length > 0) _log.AppendText(shown.Replace("\r\n", "\n").Replace("\n", "\r\n"));
                }
            }
            catch (IOException) { }
        }

        int SentinelCode()
        {
            Match m = Regex.Match(_all.ToString(), @"__CLASHGUARD_EXIT__ (-?\d+)");
            return m.Success ? int.Parse(m.Groups[1].Value) : -1;
        }

        void Finish(int code)
        {
            _running = false;
            bool ok = code == 0;
            List<TestResult> tests = _action.ParseTests ? ParseTests(_all.ToString()) : new List<TestResult>();
            if (tests.Count > 0) ShowTests(tests);
            string msg = ok ? _action.Success : _action.Failure + "（退出码 " + code + "）";
            if (tests.Count > 0)
            {
                int pass = 0, fail = 0, skip = 0;
                foreach (TestResult t in tests)
                {
                    if (t.State == "PASS") pass++; else if (t.State == "FAIL") fail++; else skip++;
                }
                msg += "\n验收：通过 " + pass + " 项，失败 " + fail + " 项，跳过 " + skip + " 项（9-11 是会短暂断网的破坏性验收，需要单独跑）。";
            }
            Done(code, msg, ok);
        }

        void Done(int? code, string message, bool ok)
        {
            _running = false;
            _done = true;
            ExitCode = code;
            Mark mark = ok ? Mark.Ok : code == null ? Mark.Warn : Mark.Fail;
            _bar.Stop(Marks.Color(mark));
            _mark.Spin = false;
            _mark.Mark = mark;
            _title.Text = _action.Title + (ok ? "：完成" : code == null ? "：没有开始" : "：没有全部成功");
            _status.Text = message;
            _status.ForeColor = ok ? Theme.Text : code == null ? Theme.Muted : Theme.BadText;
            LayoutHeader();
            _close.Enabled = true;
            _diag.Visible = code != null && !ok;
            if (ok && FollowUp != null && !string.IsNullOrEmpty(FollowUpText))
            {
                _followUp.Text = FollowUpText;
                _followUp.Visible = true;
            }
            if (!_preview) App.Log("run " + _action.Key + " done code=" + (code.HasValue ? code.Value.ToString() : "none"));
            if (Finished != null) Finished(this);
        }

        public static List<TestResult> ParseTests(string text)
        {
            // Keep the last result per test (deploy.ps1 may print acceptance twice).
            var map = new SortedDictionary<int, TestResult>();
            // acceptance.ps1 writes "TEST 9 PASS", disruptive.ps1 writes "TEST9 PASS".
            foreach (Match m in Regex.Matches(text, @"TEST ?(\d+) (PASS|FAIL|SKIP) ?([^\r\n]*)"))
            {
                int n = int.Parse(m.Groups[1].Value);
                map[n] = new TestResult { Number = n, State = m.Groups[2].Value, Detail = m.Groups[3].Value };
            }
            var list = new List<TestResult>(map.Values);
            // Run order, not number order: 12 runs right after 8, the disruptive 9-11
            // after it, and anything skipped goes to the bottom.
            list.Sort((a, b) =>
            {
                int c = (a.State == "SKIP").CompareTo(b.State == "SKIP");
                return c != 0 ? c : Place(a.Number).CompareTo(Place(b.Number));
            });
            return list;
        }

        static int Place(int n) { return n >= 9 && n <= 11 ? n + 100 : n; }

        void ShowTests(List<TestResult> tests)
        {
            _tests.BeginUpdate();
            _tests.Items.Clear();
            int pass = 0, fail = 0;
            foreach (TestResult t in tests)
            {
                _tests.Items.Add(t);
                if (t.State == "PASS") pass++; else if (t.State == "FAIL") fail++;
            }
            _tests.EndUpdate();
            _testsTitle.Text = "验收结果 · 通过 " + pass + " 项" + (fail > 0 ? "，失败 " + fail + " 项" : "");
            _testsTitle.ForeColor = fail > 0 ? Theme.BadText : Theme.Text;
            _testsCard.Visible = true;
            FitTests();
        }

        /// <summary>Every result row when the window has room, keeping at least a few lines of log below.</summary>
        void FitTests()
        {
            int rows = _tests.Items.Count;
            Control body = _testsCard.Parent;
            int room = body.ClientSize.Height - body.Padding.Vertical - Ui.Px(12) - Ui.Px(110) - _testsCard.Padding.Vertical - Ui.Px(2);
            int fit = Math.Max(3, room / _tests.ItemHeight);
            _testsCard.Height = _testsCard.Padding.Vertical + _tests.ItemHeight * Math.Min(rows, fit) + Ui.Px(2);
        }
    }

    /// <summary>
    /// The newest acceptance results the tray has (「运行验收」 or 「开启断网保护」, which runs
    /// them too), read back from its run log for the main window.
    /// </summary>
    sealed class LastRun
    {
        public string LogPath;
        public DateTime Time;
        public List<TestResult> Tests;
        public bool Finished;  // the log has the script's last lines (acceptance.ps1's SUMMARY, disruptive.ps1's RESULT)
        public bool Running;   // no SUMMARY yet and written to in the last 15 minutes

        static string _cacheKey, _disruptiveKey;
        static LastRun _cache, _disruptive;

        /// <summary>For previews: <see cref="Override"/> and <see cref="OverrideDisruptive"/> (sample results, or none) instead of this machine's logs.</summary>
        public static bool Preview;
        public static LastRun Override, OverrideDisruptive;

        /// <summary>The newest run with results of tests 1-8 and 12 (运行验收, or the acceptance inside 开启保护).</summary>
        public static LastRun Read()
        {
            if (Preview) return Override;
            return Find(n => n.StartsWith("run-acceptance-", StringComparison.Ordinal) || n.StartsWith("run-on-", StringComparison.Ordinal),
                "SUMMARY pass=", ref _cacheKey, ref _cache);
        }

        /// <summary>The newest run of the disruptive tests 9-11 (disruptive.ps1 ends with RESULT lines).</summary>
        public static LastRun ReadDisruptive()
        {
            if (Preview) return OverrideDisruptive;
            return Find(n => n.StartsWith("run-disruptive-", StringComparison.Ordinal), "RESULT ", ref _disruptiveKey, ref _disruptive);
        }

        static LastRun Find(Func<string, bool> name, string done, ref string cacheKey, ref LastRun cache)
        {
            try
            {
                var dir = new DirectoryInfo(Paths.RunsDir);
                if (!dir.Exists) return null;
                FileInfo[] logs = dir.GetFiles("run-*.log").Where(f => name(f.Name))
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(5).ToArray();
                string key = string.Join("|", logs.Select(f => f.Name + ":" + f.Length + ":" + f.LastWriteTimeUtc.Ticks));
                if (key == cacheKey) return cache;
                LastRun found = null;
                foreach (FileInfo f in logs)
                {
                    string text = Probe.ReadTail(f.FullName, 256 * 1024) ?? "";
                    var r = new LastRun { LogPath = f.FullName, Time = f.LastWriteTime, Tests = RunnerForm.ParseTests(text) };
                    r.Finished = text.Contains(done);
                    r.Running = !r.Finished && (DateTime.Now - f.LastWriteTime).TotalMinutes < 15;
                    // A run that failed before the tests (UAC declined, deploy error) says nothing about them.
                    if (r.Tests.Count > 0 || r.Running) { found = r; break; }
                }
                cacheKey = key;
                cache = found;
                return found;
            }
            catch (Exception e)
            {
                App.Log("last run: " + e.Message);
                return null;
            }
        }
    }
}
