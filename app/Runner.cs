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
                Running = "正在把配置写入 Clash Verge（设为当前配置，并开启 TUN 和开机自启）…",
                Success = "配置已写入 Clash Verge。",
                Failure = "写入失败，请查看下方日志中的错误信息。",
            };
        }

        public static ScriptAction Disruptive()
        {
            return new ScriptAction
            {
                Key = "disruptive", Title = "破坏性验收", Script = RepoScript("disruptive.ps1"),
                Elevated = true, MustNotInterrupt = true, ParseTests = true,
                Running = "正在运行破坏性验收：依次模拟出口失效、代理服务停止、Clash Verge 界面退出。期间会短暂断网，每项结束后自动恢复，约需 2-5 分钟…",
                Success = "破坏性验收全部通过：出口失效或代理服务停止时，都不会暴露真实 IP。",
                Failure = "有项目未通过。请查看日志中的 restored= 行；如果网络没有恢复，请按「遇到问题」页的步骤处理。",
            };
        }

        public static ScriptAction InstallClashVerge()
        {
            return new ScriptAction
            {
                Key = "winget-clash-verge", Title = "安装 Clash Verge Rev",
                Command = "winget install --id ClashVergeRev.ClashVergeRev -e --accept-package-agreements --accept-source-agreements",
                Running = "正在通过 winget 下载并安装 Clash Verge Rev（需要能访问 GitHub，可能会弹出管理员确认）…",
                Success = "Clash Verge Rev 已安装。",
                Failure = "安装未成功。可以点击「打开下载页」，手动下载 x64-setup.exe 安装。",
            };
        }

        public static ScriptAction Off()
        {
            return new ScriptAction
            {
                Key = "off", Title = "关闭断网保护", Script = Paths.OffScript, Elevated = true, MustNotInterrupt = true,
                Running = "正在关闭断网保护，删除 ClashGuard 的过滤规则…",
                Success = "断网保护已关闭，过滤规则已删除，Clash Verge 可照常使用。\n请注意：此后代理一旦断开，程序会直接使用真实 IP 联网。如果是误操作，请点击下方的「重新开启保护」。",
                Failure = "关闭未完成，请查看日志中的 FAIL 行。如果仍然无法上网，请按「遇到问题」页的步骤处理。",
            };
        }

        /// <param name="mode">auto, chain or direct (acceptance test 2 checks the profile matches)</param>
        public static ScriptAction On(string mode = "auto")
        {
            return new ScriptAction
            {
                Key = "on", Title = "开启断网保护",
                Script = RepoScript("deploy.ps1"),
                Args = "-Mode " + mode + " -UserAppData " + Quote(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)) +
                       " -UserSid " + Quote(FolderAcl.UserSid),
                Elevated = true, MustNotInterrupt = true, ParseTests = true,
                Running = "正在开启断网保护（备份 → 浏览器 WebRTC 设置 → 写入过滤规则 → 普通验收），约需 1-2 分钟…",
                Success = "断网保护已开启，普通验收全部通过。",
                Failure = "未能全部完成，请查看下方标红的项目和日志中的 FAIL 行。\n如果只是验收未通过，断网保护本身可能已经开启。",
            };
        }

        public static ScriptAction Restore()
        {
            return new ScriptAction
            {
                Key = "restore", Title = "恢复到部署前", Script = Paths.RestoreScript, Elevated = true, MustNotInterrupt = true,
                Running = "正在恢复到部署前的状态…",
                Success = "已恢复到部署前的状态，ClashGuard 的过滤规则和自愈任务均已移除。",
                Failure = "恢复未完成，请查看日志中的 FAIL 行；如果无法上网，请按「遇到问题」页的步骤处理。",
            };
        }

        public static ScriptAction Acceptance()
        {
            return new ScriptAction
            {
                Key = "acceptance", Title = "普通验收",
                Script = RepoScript("acceptance.ps1"),
                Args = "-Mode auto", Elevated = false, ParseTests = true,
                Running = "正在运行普通验收（不会断网），约需 30-60 秒…",
                Success = "普通验收全部通过。",
                Failure = "有项目未通过，请查看下方标红的项目。",
            };
        }

        /// <summary>设置 → 收紧权限: only administrators, SYSTEM and this user may change the program folder.</summary>
        public static ScriptAction HardenFolder(string dir)
        {
            return new ScriptAction
            {
                Key = "harden", Title = "收紧程序文件夹权限", Script = RepoScript("harden_appdir.ps1"),
                Args = "-Dir " + Quote(dir) + " -UserSid " + Quote(FolderAcl.UserSid), Elevated = true,
                Running = "正在收紧程序文件夹的权限：管理员和系统完全控制，你的账户可以修改，其他账户只能读取和运行…",
                Success = "程序文件夹的权限已收紧：其他账户只能读取和运行其中的文件，不能再修改。",
                Failure = "没有完成，请查看日志中的 FAIL 或 REFUSED 行。",
            };
        }

        /// <param name="listFile">one full .exe path per line; empty for none</param>
        public static ScriptAction DirectApps(string listFile)
        {
            return new ScriptAction
            {
                Key = "direct", Title = "设置直连程序", Script = RepoScript("direct_apps.ps1"),
                Args = "-ListFile " + Quote(listFile), Elevated = true, MustNotInterrupt = true,
                Running = "正在更新直连程序，并重新写入断网保护的过滤规则…",
                Success = "直连程序已更新。列表中的程序可以绕过代理、使用真实 IP 联网，其他程序仍受断网保护。",
                Failure = "更新未完成，请查看日志中的 FAIL 行。原有的过滤规则保持不变。",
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
        // Keyed by the scripts' numbers (their logs keep them).
        static readonly Dictionary<int, string> TestNames = new Dictionary<int, string>
        {
            { 1, "Clash Verge 设置正确（规则模式、TUN、开机自启、关闭 IPv6）" },
            { 2, "兜底规则指向海外出口组，出口为住宅（或跳板）" },
            { 3, "国内网站直连，不经过代理" },
            { 4, "各海外检测源看到同一个出口 IP" },
            { 5, "DNS 无泄漏（fake-ip、无 AAAA 记录、DoH 经海外出口）" },
            { 6, "直接访问 IP 地址（1.1.1.1）同样经海外出口" },
            { 7, "断网保护安装日志中没有失败记录" },
            { 8, "WFP 过滤规则完整，绕过 TUN 的连接被拦截，自愈任务正常" },
            { 9, "出口失效时，海外访问失败且不绕过代理" },
            { 10, "代理服务停止后，普通程序被拦截" },
            { 11, "退出 Clash Verge 界面后不泄漏" },
            { 12, "海外 UDP（WebRTC、QUIC）不暴露真实 IP，浏览器 WebRTC 设置到位" },
        };

        /// <summary>The scripts' numbers of 普通验收 (shown as 1-9) and 破坏性验收 (shown as 1-3), in order.</summary>
        public static readonly int[] QuietTests = { 1, 2, 3, 4, 5, 6, 7, 8, 12 };
        public static readonly int[] DisruptiveTests = { 9, 10, 11 };

        public static bool IsDisruptive(int n) { return n >= 9 && n <= 11; }

        /// <summary>The number shown for a test: its place in 普通验收 or 破坏性验收.</summary>
        public static int TestLabel(int n)
        {
            int i = Array.IndexOf(IsDisruptive(n) ? DisruptiveTests : QuietTests, n);
            return i >= 0 ? i + 1 : n;
        }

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
            // Tall enough for all nine results above the log; smaller screens get what fits.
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
            _testsTitle = new Label { Text = action.Key == "disruptive" ? "破坏性验收结果" : "普通验收结果", AutoSize = true, Font = Theme.Strong, Location = new Point(Ui.Px(14), Ui.Px(10)) };
            _tests = new EntryList(Ui.Px(400), 4) { Dock = DockStyle.Fill, Margin = Padding.Empty };
            _tests.ItemHeight = Ui.Px(40);
            _tests.Describe = o =>
            {
                var t = (TestResult)o;
                string name;
                if (!TestNames.TryGetValue(t.Number, out name)) name = "";
                return new EntryRow
                {
                    Title = TestLabel(t.Number) + ".  " + name, Detail = t.Detail,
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
                Dialog.Show(this, "脚本正在修改断网保护的规则，中途停止可能导致断网。请等待它运行结束。", "ClashGuard",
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
                Done(null, "找不到脚本：" + (_action.Script ?? "scripts\\ 目录") + "\n请从完整的发布包（包含 scripts 文件夹）中运行 ClashGuard.exe。", false);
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
                Done(null, "已取消（没有在管理员确认窗口中选择「是」）。", false);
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
            // Only this run's group: acceptance.ps1 also lists the disruptive tests as not run.
            bool disruptive = _action.Key == "disruptive";
            List<TestResult> tests = _action.ParseTests ? ParseTests(_all.ToString()).Where(t => IsDisruptive(t.Number) == disruptive).ToList() : new List<TestResult>();
            if (tests.Count > 0) ShowTests(tests);
            string msg = ok ? _action.Success : _action.Failure + "（退出码 " + code + "）";
            if (tests.Count > 0)
            {
                int pass = 0, fail = 0, skip = 0;
                foreach (TestResult t in tests)
                {
                    if (t.State == "PASS") pass++; else if (t.State == "FAIL") fail++; else skip++;
                }
                msg += "\n" + (disruptive ? "破坏性验收" : "普通验收") + "：通过 " + pass + " 项，失败 " + fail + " 项" + (skip > 0 ? "，跳过 " + skip + " 项" : "") + "。";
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
            _title.Text = _action.Title + (ok ? "：完成" : code == null ? "：未开始" : "：未全部成功");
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
            _testsTitle.Text = (_action.Key == "disruptive" ? "破坏性验收结果" : "普通验收结果") + " · 通过 " + pass + " 项" + (fail > 0 ? "，失败 " + fail + " 项" : "");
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

        /// <summary>The newest run with results of 普通验收 (scripts' 1-8 and 12: 运行验收, or the acceptance inside 开启保护).</summary>
        public static LastRun Read()
        {
            if (Preview) return Override;
            return Find(n => n.StartsWith("run-acceptance-", StringComparison.Ordinal) || n.StartsWith("run-on-", StringComparison.Ordinal),
                "SUMMARY pass=", ref _cacheKey, ref _cache);
        }

        /// <summary>The newest run of 破坏性验收 (scripts' 9-11; disruptive.ps1 ends with RESULT lines).</summary>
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
