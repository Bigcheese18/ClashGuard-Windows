using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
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
                Running = "正在关闭断网保护，恢复原来的防火墙设置…",
                Success = "已关闭。网络恢复成部署前的防火墙设置，Clash Verge 照常可用。\n注意：现在代理一挂，程序会直接用真实 IP 上网。点错了的话，点下面的「重新开启保护」。",
                Failure = "关闭没有完成。脚本出错时会自动把出站放开，先试试能不能上网。",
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
                Running = "正在开启断网保护（备份 → 装杀开关 → 验收 1-8），大约 1-2 分钟…",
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
                Success = "已恢复到部署前。ClashGuard 的防火墙规则和自愈任务都已移除。",
                Failure = "恢复没有完成。看日志里的 FAIL 行；断网的话按「断网了怎么办」处理。",
            };
        }

        public static ScriptAction Acceptance()
        {
            return new ScriptAction
            {
                Key = "acceptance", Title = "运行验收 1-8",
                Script = RepoScript("acceptance.ps1"),
                Args = "-Mode auto", Elevated = false, ParseTests = true,
                Running = "正在运行验收 1-8（不会断网），大约 30-60 秒…",
                Success = "验收 1-8 全部通过。",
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
            { 2, "兜底规则走海外组，正在用的是住宅出口" },
            { 3, "国内网站直连" },
            { 4, "多个海外查询源看到同一个海外 IP" },
            { 5, "DNS 不泄漏（fake-ip、无 AAAA、DoH 走海外）" },
            { 6, "直接访问 1.1.1.1 也走住宅出口" },
            { 7, "杀开关安装日志没有失败" },
            { 8, "防火墙阻断、放行规则、自愈任务都在" },
            { 9, "出口挂掉时海外失败、不回落直连" },
            { 10, "停掉代理服务后普通程序被拦" },
            { 11, "退出 Clash Verge 界面不泄漏" },
        };

        readonly ScriptAction _action;
        readonly Label _status;
        readonly ProgressBar _bar;
        readonly TextBox _log;
        readonly ListView _tests;
        readonly Button _close;
        readonly Button _diag;
        readonly Button _followUp;
        readonly Timer _timer;
        readonly StringBuilder _all = new StringBuilder();
        readonly Decoder _decoder = new UTF8Encoding(false).GetDecoder();
        Process _proc;
        string _logPath;
        long _pos;
        bool _running;

        /// <summary>Exit code, or null when the user cancelled UAC / it never started.</summary>
        public int? ExitCode { get; private set; }
        public event Action<RunnerForm> Finished;
        public Action ExportDiagnostics;
        /// <summary>Optional next step offered after success (e.g. turn protection back on after "off").</summary>
        public string FollowUpText;
        public Action FollowUp;

        public RunnerForm(ScriptAction action)
        {
            _action = action;
            Text = "ClashGuard · " + action.Title;
            Icon = Icons.Get(Icons.Brand, Glyph.Check, 32);
            Font = Ui.Font;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = Ui.Size(620, 460);
            MinimumSize = Ui.Size(480, 360);

            _status = new Label
            {
                Dock = DockStyle.Top, AutoSize = false, Height = Ui.Px(52), Padding = Ui.Pad(12, 10, 12, 4),
                Text = action.Running, Font = Ui.Bold,
            };
            _bar = new ProgressBar { Dock = DockStyle.Top, Style = ProgressBarStyle.Marquee, Height = Ui.Px(6), MarqueeAnimationSpeed = 30 };
            _tests = new ListView
            {
                Dock = DockStyle.Top, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
                Height = Ui.Px(200), Visible = false,
            };
            _tests.Columns.Add("#", Ui.Px(36));
            _tests.Columns.Add("结果", Ui.Px(60));
            _tests.Columns.Add("检查什么", Ui.Px(480));
            _log = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true,
                Font = new Font("Consolas", 9f), BackColor = Color.FromArgb(250, 250, 250),
            };

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = Ui.Px(46), Padding = Ui.Pad(8, 8, 8, 8),
            };
            _close = new Button { Text = "关闭", AutoSize = true, Enabled = !action.MustNotInterrupt };
            _close.Click += (s, e) => Close();
            _diag = new Button { Text = "导出诊断包", AutoSize = true, Visible = false };
            _diag.Click += (s, e) => { if (ExportDiagnostics != null) ExportDiagnostics(); };
            _followUp = new Button { AutoSize = true, Visible = false, Font = Ui.Bold };
            _followUp.Click += (s, e) =>
            {
                Action next = FollowUp;
                Close(); // the tray allows one runner at a time, so close this one first
                if (next != null) next();
            };
            buttons.Controls.Add(_close);
            buttons.Controls.Add(_followUp);
            buttons.Controls.Add(_diag);

            Controls.Add(_log);
            Controls.Add(_tests);
            Controls.Add(_bar);
            Controls.Add(_status);
            Controls.Add(buttons);

            _timer = new Timer { Interval = 300 };
            _timer.Tick += (s, e) => Pump();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_running && _action.MustNotInterrupt)
            {
                e.Cancel = true;
                MessageBox.Show(this, "脚本还在改防火墙，中途停下可能导致断网。请等它跑完。", "ClashGuard",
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
            ExitCode = code;
            _bar.Style = ProgressBarStyle.Continuous;
            _bar.Value = _bar.Maximum;
            _status.Height = Ui.Px(message.Split('\n').Length > 2 ? 84 : 64);
            _status.Text = message;
            _status.ForeColor = ok ? Icons.Green : (code == null ? SystemColors.ControlText : Icons.Red);
            _close.Enabled = true;
            _diag.Visible = code != null && !ok;
            if (ok && FollowUp != null && !string.IsNullOrEmpty(FollowUpText))
            {
                _followUp.Text = FollowUpText;
                _followUp.Visible = true;
            }
            App.Log("run " + _action.Key + " done code=" + (code.HasValue ? code.Value.ToString() : "none"));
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
            return new List<TestResult>(map.Values);
        }

        void ShowTests(List<TestResult> tests)
        {
            _tests.BeginUpdate();
            _tests.Items.Clear();
            foreach (TestResult t in tests)
            {
                string name;
                if (!TestNames.TryGetValue(t.Number, out name)) name = "";
                string state = t.State == "PASS" ? "通过" : t.State == "FAIL" ? "失败" : "跳过";
                var item = new ListViewItem(new[] { t.Number.ToString(), state, name });
                item.ToolTipText = t.Detail;
                if (t.State == "FAIL") item.ForeColor = Icons.Red;
                else if (t.State == "SKIP") item.ForeColor = SystemColors.GrayText;
                _tests.Items.Add(item);
            }
            _tests.ShowItemToolTips = true;
            _tests.EndUpdate();
            _tests.Visible = true;
        }
    }
}
