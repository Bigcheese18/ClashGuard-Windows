using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace ClashGuard
{
    /// <summary>
    /// First-time deploy, the same steps as AI_DEPLOY.md but clicked through:
    /// checks → connection mode → nodes → write profile → service + TUN → kill switch → done.
    /// Every system change goes through the repo's scripts via the runner window.
    /// </summary>
    sealed class WizardForm : Form
    {
        static readonly string[] Steps = { "准备", "连接方式", "节点信息", "写入配置", "服务和 TUN", "开启保护", "完成" };
        static readonly string[] Subtitles =
        {
            "检查这台电脑能不能开始部署。全部打勾后点「下一步」。",
            "选住宅 IP 怎么连。不确定就选 A。",
            "粘贴节点信息，每一项下面会显示认出来的内容。",
            "确认一下，然后写进 Clash Verge。",
            "在 Clash Verge 里点两下，下面五项全部打勾就可以继续。",
            "最后一步：打开断网保护。",
            "",
        };

        readonly TrayApp _app;
        readonly Stepper _stepper;
        readonly Label _title, _subtitle;
        readonly Panel _host;
        readonly FlatButton _back, _next, _cancel;
        readonly Timer _poll;
        readonly List<Control> _pages = new List<Control>();
        readonly int _cw; // content width
        int _page;
        bool _busy;

        // state
        bool _chain = true;
        JumpNode _j1, _j2;
        Residential _res;
        bool _installed, _deployed;
        string _pendingProfile;

        // page 0
        StatusLine _p0Location, _p0Verge, _p0Init, _p0Protect;
        FlatButton _p0Winget, _p0Download, _p0InitBtn, _p0OffBtn, _p0Folder;
        bool _p0Ok;
        // page 1
        ChoiceCard _rbChain, _rbDirect;
        // page 2
        TextBox _tbJ1, _tbJ2, _tbRes;
        StatusLine _lbJ1, _lbJ2, _lbRes;
        Control _jumpBox;
        // page 3
        Label _p3Summary;
        StatusLine _p3Status;
        FlatButton _p3Install;
        // page 4
        StatusLine[] _p4Checks;
        string[] _p4Names;
        StatusLine _p4Hint;
        bool _p4Ok;
        int _p4Busy;
        // page 5
        StatusLine _p5Status;
        FlatButton _p5Deploy;

        // Preview mode (ClashGuard.exe --preview-wizard <page>): no tray, no actions,
        // free navigation. For checking the layout; nothing on the machine changes.
        readonly bool _preview;
        LocalState _previewLocal;

        bool Restricted { get { return _app != null ? _app.Restricted : Paths.DataDirIsFallback; } }

        LocalState Local
        {
            get { return _app != null ? _app.Local : (_previewLocal ?? (_previewLocal = Probe.Local())); }
        }

        bool Run(ScriptAction a, Action<int?> done)
        {
            if (_app == null)
            {
                MessageBox.Show(this, "预览模式不执行任何操作（" + a.Title + "）。", "ClashGuard");
                return false;
            }
            return _app.RunAction(a, this, done);
        }

        public static WizardForm Preview(int page)
        {
            var w = new WizardForm(null);
            w._tbJ1.Text = "hysteria2://example-password@hy.example.com:443/?sni=hy.example.com#HY2-Tokyo";
            w._tbJ2.Text = "vless://not-a-uuid@203.0.113.10:443?security=reality";
            w._tbRes.Text = "192.0.2.5:1080:user1:example";
            w.Go(Math.Max(0, Math.Min(page, Steps.Length - 1)));
            w.Shown += (s, e) => w.ActiveControl = null; // no focused box with its text selected in screenshots
            return w;
        }

        public WizardForm(TrayApp app)
        {
            _app = app;
            _preview = app == null;
            Text = "ClashGuard · 部署向导" + (_preview ? "（预览，不会执行任何操作）" : "");
            Theme.Window(this);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = Ui.Size(860, 640);
            MinimumSize = Ui.Size(780, 560);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            if (Height > wa.Height - Ui.Px(20)) Height = Math.Max(MinimumSize.Height, wa.Height - Ui.Px(20));
            _cw = Ui.Px(580);

            // left: the steps
            var side = new Panel { Dock = DockStyle.Left, Width = Ui.Px(200), BackColor = Theme.Surface };
            side.Controls.Add(new Label { Text = "部署向导", AutoSize = true, Font = Theme.H2, Location = new Point(Ui.Px(20), Ui.Px(22)) });
            side.Controls.Add(new Label
            {
                Text = "大约 5-10 分钟，中间会弹几次\n管理员确认（UAC）", AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small,
                Location = new Point(Ui.Px(20), Ui.Px(50)),
            });
            _stepper = new Stepper(Steps) { Location = new Point(0, Ui.Px(100)), Size = new Size(Ui.Px(200), Ui.Px(46) * Steps.Length + Ui.Px(10)) };
            side.Controls.Add(_stepper);
            var line = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Theme.Border };

            // right: title, the page, buttons
            var header = new Panel { Dock = DockStyle.Top, Height = Ui.Px(84) };
            _title = new Label { AutoSize = true, Font = Theme.Title, Location = new Point(Ui.Px(28), Ui.Px(20)) };
            _subtitle = new Label { AutoSize = true, ForeColor = Theme.Muted, Location = new Point(Ui.Px(30), Ui.Px(54)), MaximumSize = new Size(_cw, 0) };
            header.Controls.Add(_title);
            header.Controls.Add(_subtitle);

            _host = new Panel { Dock = DockStyle.Fill, Padding = Ui.Pad(28, 4, 8, 4) };

            var bar = new Panel { Dock = DockStyle.Bottom, Height = Ui.Px(64), BackColor = Theme.Surface };
            var barLine = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border };
            bar.Controls.Add(barLine);
            _cancel = new FlatButton("关闭", ButtonKind.Ghost);
            _next = new FlatButton("下一步", ButtonKind.Primary) { MinimumSize = new Size(Ui.Px(110), 0) };
            _back = new FlatButton("上一步");
            _cancel.Click += (s, e) => Close();
            _next.Click += (s, e) => Next();
            _back.Click += (s, e) => Go(_page - 1);
            bar.Controls.Add(_cancel);
            bar.Controls.Add(_back);
            bar.Controls.Add(_next);
            bar.Resize += (s, e) => LayoutBar(bar);

            Controls.Add(_host);
            Controls.Add(header);
            Controls.Add(bar);
            Controls.Add(line);
            Controls.Add(side);

            _pages.Add(BuildPrepare());
            _pages.Add(BuildMode());
            _pages.Add(BuildNodes());
            _pages.Add(BuildInstall());
            _pages.Add(BuildTun());
            _pages.Add(BuildDeploy());
            _pages.Add(BuildDone());
            foreach (Control p in _pages) { p.Visible = false; _host.Controls.Add(p); }

            _poll = new Timer { Interval = 3000 };
            _poll.Tick += (s, e) => Poll();
            Go(0);
            LayoutBar(bar);
        }

        void LayoutBar(Panel bar)
        {
            int y = (bar.Height - _next.Height) / 2, pad = Ui.Px(24);
            _cancel.Location = new Point(Ui.Px(20), y);
            _next.Location = new Point(bar.Width - pad - _next.Width, y);
            _back.Location = new Point(_next.Left - Ui.Px(10) - _back.Width, y);
        }

        // ------------------------------------------------------------ helpers

        FlowLayoutPanel Page()
        {
            return new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
                Padding = Ui.Pad(0, 6, 0, 12),
            };
        }

        Label Para(string text, bool gray = false, bool bold = false, int width = 0)
        {
            return Ui.Text(text, width > 0 ? width : _cw, gray ? Theme.Muted : Theme.Text, Ui.Pad(0, 0, 0, 8), bold ? Theme.Strong : Theme.Body);
        }

        static void SetCheck(StatusLine l, bool? ok, string text)
        {
            l.Set(Marks.Of(ok), text);
        }

        StatusLine CheckLine(int width = 0)
        {
            var l = new StatusLine(width > 0 ? width : _cw - Ui.Px(32), Theme.Strong) { AutoHide = false, Margin = Ui.Pad(0, 4, 0, 4) };
            return l;
        }

        static FlowLayoutPanel Row(params Control[] cs)
        {
            var r = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Margin = Ui.Pad(24, 2, 0, 8) };
            foreach (Control c in cs) r.Controls.Add(c);
            return r;
        }

        static FlatButton Btn(string text, EventHandler click, ButtonKind kind = ButtonKind.Secondary, char glyph = '\0')
        {
            var b = new FlatButton(text, kind, glyph);
            b.Click += click;
            return b;
        }

        Section Card(string title = null, string subtitle = null)
        {
            return new Section(_cw, title, subtitle);
        }

        // ------------------------------------------------------------ navigation

        void Go(int page)
        {
            if (page < 0 || page >= _pages.Count) return;
            _pages[_page].Visible = false;
            _page = page;
            _pages[_page].Visible = true;
            _title.Text = _page == 6 ? "部署完成" : Steps[_page];
            _subtitle.Text = Subtitles[_page].Length > 0 ? "第 " + (_page + 1) + " 步，共 " + Steps.Length + " 步 · " + Subtitles[_page] : "";
            _stepper.Current = _page == 6 && _deployed ? Steps.Length : _page;
            if (_page == 2) _jumpBox.Visible = _chain;
            if (_page == 3) RenderSummary();
            if (_page == 0 || _page == 4) { _poll.Start(); Poll(); }
            else _poll.Stop();
            UpdateButtons();
        }

        void UpdateButtons()
        {
            _back.Visible = _page > 0 && _page < 6;
            _back.Enabled = !_busy && _page > 0 && _page < 6 && !_deployed;
            _next.Text = _page == 6 ? "完成" : "下一步";
            bool can;
            switch (_page)
            {
                case 0: can = _p0Ok; break;
                case 2: can = _res != null && (!_chain || (_j1 != null && (_tbJ2.Text.Trim().Length == 0 || _j2 != null))); break;
                case 3: can = _installed; break;
                case 4: can = _p4Ok; break;
                case 5: can = _deployed; break;
                default: can = true; break;
            }
            _next.Enabled = !_busy && (can || _preview);
            if (_next.Parent != null) LayoutBar((Panel)_next.Parent);
        }

        void Next()
        {
            if (_page == 6) { Close(); return; }
            Go(_page + 1);
        }

        void Poll()
        {
            if (_page == 0) RefreshPrepare();
            else if (_page == 4) RefreshTun();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_installed && !_deployed && e.CloseReason == CloseReason.UserClosing)
            {
                DialogResult r = MessageBox.Show(this,
                    "配置已经写进 Clash Verge，但断网保护还没开启。\n之后可以从托盘菜单「部署向导」接着做。\n\n确定退出向导吗？",
                    "ClashGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (r != DialogResult.Yes) { e.Cancel = true; return; }
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _poll.Stop();
            _poll.Dispose();
            DeletePending();
            base.OnFormClosed(e);
        }

        // ------------------------------------------------------------ 0. prepare

        Control BuildPrepare()
        {
            FlowLayoutPanel p = Page();
            var intro = new Callout(_cw);
            intro.Set(Mark.Info, "向导会把这台电脑配置成：国内网站直连，海外网站全部走住宅 IP，代理一断开就自动断网。");
            p.Controls.Add(intro);

            Section checks = Card("检查环境");
            _p0Location = CheckLine();
            _p0Folder = Btn("打开 ClashGuard 所在文件夹", (s, e) => Shell.Open(Paths.ExeDir), ButtonKind.Secondary, Theme.GlyphFolder);
            _p0Verge = CheckLine();
            _p0Winget = Btn("用 winget 自动安装", (s, e) => RunAndRefresh(ScriptAction.InstallClashVerge()), ButtonKind.Primary);
            _p0Download = Btn("打开下载页（选 x64-setup.exe）", (s, e) => Shell.Open("https://github.com/clash-verge-rev/clash-verge-rev/releases"), ButtonKind.Secondary, Theme.GlyphOpen);
            _p0Init = CheckLine();
            _p0InitBtn = Btn("打开一次 Clash Verge", (s, e) => OpenClashVerge(), ButtonKind.Secondary, Theme.GlyphOpen);
            _p0Protect = CheckLine();
            _p0OffBtn = Btn("关闭保护", (s, e) => { if (_app == null || _app.ConfirmOff(this)) RunAndRefresh(ScriptAction.Off()); }, ButtonKind.Danger, Theme.GlyphPower);
            checks.Add(_p0Location, Row(_p0Folder), _p0Verge, Row(_p0Winget, _p0Download), _p0Init, Row(_p0InitBtn), _p0Protect, Row(_p0OffBtn));
            p.Controls.Add(checks);

            Section need = Card("还需要准备");
            need.Add(Para("• 一个住宅 SOCKS5：host、端口、账号、密码\n• 选链式代理的话，再准备 1-2 个跳板节点的分享链接（hysteria2://、vless:// 等）", false, false, need.ContentWidth));
            p.Controls.Add(need);
            return p;
        }

        void RefreshPrepare()
        {
            bool restricted = Restricted;
            SetCheck(_p0Location, !restricted, restricted
                ? "程序被安全软件限制了。" + TrayApp.RestrictedText.Replace("\n", "")
                : "程序位置正常");
            _p0Folder.Parent.Visible = restricted;

            string verge = Paths.FindClashVergeExe();
            SetCheck(_p0Verge, verge != null, verge != null ? "已安装 Clash Verge Rev" : "还没装 Clash Verge Rev：用 winget 装，或下载安装包装好后回到这里");
            bool winget = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe"));
            _p0Winget.Visible = winget;
            _p0Winget.Parent.Visible = verge == null;

            bool init = Directory.Exists(Paths.VergeDataDir);
            SetCheck(_p0Init, verge == null ? (bool?)null : init,
                init ? "Clash Verge 已经初始化" : "Clash Verge 需要先打开一次（让它生成配置目录），打开后不用做任何设置");
            _p0InitBtn.Parent.Visible = verge != null && !init;

            LocalState l = Local;
            bool deployed = l != null && l.Deployed;
            bool on = deployed && !l.OffFlag && l.FirewallBlock;
            SetCheck(_p0Protect, l == null ? (bool?)null : !on,
                l == null ? "正在检查断网保护状态…" :
                on ? "断网保护正在运行。要重新部署，先关闭保护（向导最后会重新开启）。只是加跳板、换住宅、切换链式代理/直连的话，用「管理节点」，不用关保护" :
                deployed ? "以前部署过，保护现在是关闭的，可以重新配置" : "还没部署过，可以开始");
            _p0OffBtn.Parent.Visible = on;

            _p0Ok = !restricted && verge != null && init && l != null && !on;
            UpdateButtons();
        }

        void OpenClashVerge()
        {
            string exe = Paths.FindClashVergeExe();
            if (exe != null) Shell.Open(exe);
        }

        void RunAndRefresh(ScriptAction a)
        {
            _busy = true;
            UpdateButtons();
            bool started = Run(a, code =>
            {
                _busy = false;
                if (_app != null) _app.RefreshNow();
                Poll();
                UpdateButtons();
            });
            if (!started) { _busy = false; UpdateButtons(); }
        }

        // ------------------------------------------------------------ 1. mode

        Control BuildMode()
        {
            FlowLayoutPanel p = Page();
            _rbChain = new ChoiceCard("A. 链式代理（推荐）",
                "本机 → 跳板节点 → 住宅 SOCKS5 → 网站\n需要跳板节点 + 住宅 SOCKS5。住宅服务商只看到跳板的 IP，本地网络只看到你在连跳板节点。", _cw)
            { Checked = true, Margin = Ui.Pad(0, 0, 0, 10) };
            _rbDirect = new ChoiceCard("B. 直连",
                "本机 → 住宅 SOCKS5 → 网站\n只要住宅 SOCKS5，前提是服务商支持从你的网络直接连。SOCKS5 本身不加密：账号密码和你访问的域名会明文经过本地网络，住宅服务商能看到你的真实 IP，跨境 SOCKS5 也更容易被干扰、断流。", _cw)
            { Margin = Ui.Pad(0, 0, 0, 10) };
            _rbChain.Click += (s, e) => PickMode(true);
            _rbDirect.Click += (s, e) => PickMode(false);
            p.Controls.Add(_rbChain);
            p.Controls.Add(_rbDirect);
            p.Controls.Add(Para("不确定服务商支不支持直连，就选 A。", true));
            return p;
        }

        void PickMode(bool chain)
        {
            if (_chain != chain) _installed = false;
            _chain = chain;
            _rbChain.Checked = chain;
            _rbDirect.Checked = !chain;
        }

        // ------------------------------------------------------------ 2. nodes

        Control BuildNodes()
        {
            FlowLayoutPanel p = Page();
            Section jump = Card("跳板节点", "支持 hysteria2://、vless://（含 REALITY）、trojan://、ss://、vmess:// 分享链接");
            jump.Add(Para("跳板 1（必填）", false, true, jump.ContentWidth));
            _tbJ1 = Input(jump, "粘贴分享链接");
            _lbJ1 = Hint(jump);
            jump.Add(Para("跳板 2（可选，留空就只用一个）", false, true, jump.ContentWidth));
            _tbJ2 = Input(jump, "可以留空");
            _lbJ2 = Hint(jump);
            _jumpBox = jump;
            p.Controls.Add(jump);

            Section res = Card("住宅 SOCKS5（必填）", "host:端口:用户名:密码，或 socks5://用户名:密码@host:端口");
            _tbRes = Input(res, "host:端口:用户名:密码");
            _lbRes = Hint(res);
            p.Controls.Add(res);

            var privacy = new StatusLine(_cw) { AutoHide = false };
            privacy.Set(Mark.Info, "这些信息只写进本机 Clash Verge 的配置文件，不会上传，也不会出现在诊断包里。");
            privacy.TextColor = Theme.Muted;
            p.Controls.Add(privacy);

            _tbJ1.TextChanged += (s, e) => { _j1 = ParseJump(_tbJ1, _lbJ1, true); _installed = false; UpdateButtons(); };
            _tbJ2.TextChanged += (s, e) => { _j2 = ParseJump(_tbJ2, _lbJ2, false); _installed = false; UpdateButtons(); };
            _tbRes.TextChanged += (s, e) => { _res = ParseRes(); _installed = false; UpdateButtons(); };
            return p;
        }

        static TextBox Input(Section s, string placeholder)
        {
            var box = new InputBox(s.ContentWidth, placeholder) { Margin = Ui.Pad(0, 0, 0, 4) };
            s.Add(box);
            return box.Box;
        }

        static StatusLine Hint(Section s)
        {
            var l = new StatusLine(s.ContentWidth) { Margin = Ui.Pad(0, 2, 0, 10) };
            l.Set(null, "");
            s.Add(l);
            return l;
        }

        static JumpNode ParseJump(TextBox tb, StatusLine lb, bool required)
        {
            string t = tb.Text.Trim();
            if (t.Length == 0)
            {
                lb.Set(null, "");
                return null;
            }
            try
            {
                JumpNode n = LinkParser.ParseJump(t);
                SetCheck(lb, true, n.Summary + (n.Name.Length > 0 ? " · " + n.Name : ""));
                return n;
            }
            catch (FormatException e)
            {
                SetCheck(lb, false, "认不出来：" + e.Message);
                return null;
            }
        }

        Residential ParseRes()
        {
            string t = _tbRes.Text.Trim();
            if (t.Length == 0) { _lbRes.Set(null, ""); return null; }
            try
            {
                Residential r = LinkParser.ParseResidential(t);
                SetCheck(_lbRes, true, r.Summary);
                return r;
            }
            catch (FormatException e)
            {
                SetCheck(_lbRes, false, "认不出来：" + e.Message);
                return null;
            }
        }

        // ------------------------------------------------------------ 3. install

        Control BuildInstall()
        {
            FlowLayoutPanel p = Page();
            Section sum = Card("将要写入的配置");
            _p3Summary = Para("", false, false, sum.ContentWidth);
            sum.Add(_p3Summary);
            p.Controls.Add(sum);

            Section what = Card("会做这些");
            what.Add(Para("按仓库模板生成配置 → 用 Clash Verge 的内核校验一遍 → 退出 Clash Verge → 把配置装成当前配置，并打开 TUN 和开机自启。", true, false, what.ContentWidth));
            _p3Install = Btn("检查并写入", (s, e) => Install(), ButtonKind.Primary, Theme.GlyphSave);
            _p3Install.Margin = Ui.Pad(0, 4, 0, 4);
            what.Add(_p3Install);
            _p3Status = new StatusLine(what.ContentWidth) { Margin = Ui.Pad(0, 10, 0, 0) };
            _p3Status.Set(null, "");
            what.Add(_p3Status);
            p.Controls.Add(what);
            return p;
        }

        void RenderSummary()
        {
            var sb = new StringBuilder();
            sb.AppendLine("连接方式：" + (_chain ? "链式代理（本机 → 跳板 → 住宅 → 网站）" : "直连（本机 → 住宅 → 网站）"));
            if (_chain)
            {
                if (_j1 != null) sb.AppendLine("跳板 1：" + _j1.Summary);
                if (_j2 != null) sb.AppendLine("跳板 2：" + _j2.Summary);
            }
            if (_res != null) sb.AppendLine("住宅：" + _res.Summary);
            _p3Summary.Text = sb.ToString().TrimEnd();
            if (!_installed) _p3Status.Set(null, "");
        }

        void Status3(string text, bool? ok)
        {
            _p3Status.Set(ok == null ? Mark.Wait : Marks.Of(ok), text);
        }

        void DeletePending()
        {
            if (_pendingProfile == null) return;
            try { if (File.Exists(_pendingProfile)) File.Delete(_pendingProfile); } catch { }
            _pendingProfile = null;
        }

        void Install()
        {
            if (_preview) { Run(ScriptAction.InstallProfile("(preview)"), null); return; }
            _busy = true;
            UpdateButtons();
            _p3Install.Enabled = false;
            Status3("正在生成配置…", null);
            var jumps = new List<JumpNode>();
            if (_chain)
            {
                jumps.Add(_j1);
                if (_j2 != null) jumps.Add(_j2);
            }
            string yaml;
            try { yaml = ProfileBuilder.Build(_chain, jumps, _res); }
            catch (Exception e) { FailInstall("生成配置失败：" + e.Message); return; }

            DeletePending();
            _pendingProfile = Path.Combine(Paths.DataDir, "guard-pending.yaml");
            File.WriteAllText(_pendingProfile, yaml, new UTF8Encoding(false));
            string path = _pendingProfile;
            Status3("正在用 Clash Verge 的内核校验配置…", null);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                string err = null, skipped = null;
                try { err = CoreCheck.Validate(path); }
                catch (Exception e) { skipped = e.Message; }
                BeginInvoke((Action)(() => AfterValidate(path, err, skipped)));
            });
        }

        void AfterValidate(string path, string err, string skipped)
        {
            if (err != null)
            {
                DeletePending();
                FailInstall("内核校验没通过：" + err + "\n回到上一步检查节点信息（常见原因：链接复制不完整、REALITY 公钥不对）。");
                return;
            }
            string note = skipped != null ? "（没做内核校验：" + skipped + "）\n" : "内核校验通过。\n";

            Process[] gui = Process.GetProcessesByName("clash-verge");
            if (gui.Length > 0)
            {
                DialogResult r = MessageBox.Show(this,
                    "写配置前需要先退出 Clash Verge（装了服务的话，内核和网络不受影响）。\n现在退出吗？",
                    "ClashGuard", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
                if (r != DialogResult.OK)
                {
                    foreach (Process p in gui) p.Dispose();
                    DeletePending();
                    FailInstall("已取消：Clash Verge 还开着。");
                    return;
                }
                foreach (Process p in gui)
                {
                    try { p.Kill(); p.WaitForExit(5000); } catch { }
                    p.Dispose();
                }
            }

            Status3(note + "正在写入…", null);
            bool started = Run(ScriptAction.InstallProfile(path), code =>
            {
                DeletePending();
                _busy = false;
                _p3Install.Enabled = true;
                if (code == 0)
                {
                    _installed = true;
                    Status3(note + "已写入 Clash Verge，设为当前配置。", true);
                    UpdateButtons();
                    Go(4);
                }
                else
                {
                    FailInstall(note + "写入没成功（退出码 " + (code.HasValue ? code.Value.ToString() : "无") + "），看执行窗口里的报错。");
                }
            });
            if (!started)
            {
                DeletePending();
                FailInstall("没能开始写入（另一个操作还在运行？）。");
            }
        }

        void FailInstall(string message)
        {
            _busy = false;
            _p3Install.Enabled = true;
            Status3(message, false);
            UpdateButtons();
        }

        // ------------------------------------------------------------ 4. service + TUN

        Control BuildTun()
        {
            FlowLayoutPanel p = Page();
            Section how = Card("在 Clash Verge 里操作");
            how.Add(Para("1. 点下面的「打开 Clash Verge」\n2. 设置 → 虚拟网卡模式 → 安装服务（弹出 UAC 点「是」）\n3. 打开「虚拟网卡模式」开关", false, false, how.ContentWidth));
            var open = Btn("打开 Clash Verge", (s, e) => OpenClashVerge(), ButtonKind.Primary, Theme.GlyphOpen);
            open.Margin = Ui.Pad(0, 2, 0, 8);
            how.Add(open);

            var pics = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Ui.Pad(0, 4, 0, 0) };
            int pw = (how.ContentWidth - Ui.Px(12)) / 2 - 2;
            foreach (string img in new[] { "clash-verge-install-service.png", "clash-verge-tun-switch.png" })
            {
                string f = Paths.RootDir == null ? null : Path.Combine(Paths.RootDir, "docs", "images", img);
                if (f == null || !File.Exists(f)) continue;
                var pb = new PictureBox
                {
                    Size = new Size(pw, pw * 170 / 290), SizeMode = PictureBoxSizeMode.Zoom, Cursor = Cursors.Hand,
                    BorderStyle = BorderStyle.FixedSingle, Margin = pics.Controls.Count == 0 ? Ui.Pad(0, 0, 12, 0) : Padding.Empty,
                };
                try { using (var ms = new MemoryStream(File.ReadAllBytes(f))) pb.Image = new Bitmap(Image.FromStream(ms)); } catch { continue; }
                string full = f;
                pb.Click += (s, e) => Shell.Open(full);
                pics.Controls.Add(pb);
            }
            if (pics.Controls.Count > 0) how.Add(pics);
            p.Controls.Add(how);

            Section checks = Card("检查结果", "每 3 秒自动检查一次");
            _p4Names = new[] { "Clash Verge 服务在运行", "虚拟网卡（TUN）已连接", "代理端口 7897 在监听", "分流规则集已下载", "外网测试通过（经 TUN 访问 Google）" };
            _p4Checks = new StatusLine[_p4Names.Length];
            for (int i = 0; i < _p4Names.Length; i++)
            {
                _p4Checks[i] = CheckLine(checks.ContentWidth);
                SetCheck(_p4Checks[i], null, _p4Names[i]);
                checks.Add(_p4Checks[i]);
            }
            _p4Hint = new StatusLine(checks.ContentWidth) { Margin = Ui.Pad(0, 8, 0, 0) };
            _p4Hint.Set(null, "");
            checks.Add(_p4Hint);
            p.Controls.Add(checks);
            return p;
        }

        void RefreshTun()
        {
            if (Interlocked.CompareExchange(ref _p4Busy, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                CoreCheck.Readiness r = null;
                try { r = CoreCheck.Ready(); }
                catch { }
                finally { Interlocked.Exchange(ref _p4Busy, 0); }
                if (r == null || IsDisposed) return;
                try { BeginInvoke((Action)(() => RenderTun(r))); } catch (InvalidOperationException) { }
            });
        }

        void RenderTun(CoreCheck.Readiness r)
        {
            bool[] ok = { r.Service, r.Tun, r.Port, r.Rules, r.Egress };
            for (int i = 0; i < ok.Length; i++)
            {
                string name = _p4Names[i];
                if (i == 4 && !r.Egress && r.EgressDetail.Length > 0) name += "：" + r.EgressDetail;
                SetCheck(_p4Checks[i], ok[i], name);
            }
            string hint = "";
            if (!r.Service || !r.Tun) hint = "服务或 TUN 还没好：按上面 1-3 步在 Clash Verge 里操作。装完服务后要再打开一次「虚拟网卡模式」开关。";
            else if (!r.Egress)
                hint = _chain
                    ? "外网不通，多半是节点信息不对：在 Clash Verge「代理」页看 Jump 组节点的延迟。改节点就回到「节点信息」那一步重新写入。"
                    : "外网不通：在 Clash Verge「代理」页看 Overseas 组住宅的延迟。直连一直不通，多半是服务商不支持从你的网络直接连，可以回到「连接方式」改用链式代理。";
            else if (!r.Rules) hint = "规则集第一次下载要几十秒。一直没有的话，在 Clash Verge「规则」页手动更新 rule providers。";
            _p4Hint.Set(hint.Length > 0 ? Mark.Info : Mark.None, hint);
            _p4Ok = r.All;
            UpdateButtons();
        }

        // ------------------------------------------------------------ 5. deploy

        Control BuildDeploy()
        {
            FlowLayoutPanel p = Page();
            Section what = Card("开启断网保护", "会弹一次管理员确认（UAC），大约 1-2 分钟。");
            what.Add(Para("会做这些：停掉 v2rayN / sing-box、清掉系统代理 → 备份防火墙和客户端配置 → Chrome WebRTC 策略 → 杀开关（出站默认阻断，只放行 TUN 和代理内核）→ 自愈任务 → 验收 1-8、12。", true, false, what.ContentWidth));
            var safe = new StatusLine(what.ContentWidth) { AutoHide = false };
            safe.Set(Mark.Ok, "任何一步失败都会自动回滚，网络保持可用。");
            what.Add(safe);
            _p5Deploy = Btn("开始部署", (s, e) => Deploy(), ButtonKind.Primary, Theme.GlyphShield);
            _p5Deploy.Margin = Ui.Pad(0, 8, 0, 4);
            what.Add(_p5Deploy);
            _p5Status = new StatusLine(what.ContentWidth) { Margin = Ui.Pad(0, 10, 0, 0) };
            _p5Status.Set(null, "");
            what.Add(_p5Status);
            p.Controls.Add(what);
            return p;
        }

        void Deploy()
        {
            _busy = true;
            _p5Deploy.Enabled = false;
            UpdateButtons();
            _p5Status.Set(Mark.Wait, "正在部署，进度看执行窗口…");
            bool started = Run(ScriptAction.On(_chain ? "chain" : "direct"), code =>
            {
                _busy = false;
                _p5Deploy.Enabled = true;
                if (code == 0)
                {
                    _deployed = true;
                    _p5Status.Set(Mark.Ok, "部署完成，验收 1-8、12 全部通过。");
                    UpdateButtons();
                    Go(6);
                    return;
                }
                if (code == null) _p5Status.Set(Mark.Warn, "没有开始（UAC 里没点「是」）。可以再点一次「开始部署」。");
                else _p5Status.Set(Mark.Fail, "没有全部成功（退出码 " + code + "）。看执行窗口里标红的项和 FAIL 行。\n只是个别验收没过的话，保护本身可能已经开着，可以在主界面确认；修好后可以再点一次。");
                UpdateButtons();
            });
            if (!started)
            {
                _busy = false;
                _p5Deploy.Enabled = true;
                _p5Status.Set(Mark.Warn, "没能开始（另一个操作还在运行？）。");
                UpdateButtons();
            }
        }

        // ------------------------------------------------------------ 6. done

        Control BuildDone()
        {
            FlowLayoutPanel p = Page();
            var ok = new Callout(_cw);
            ok.Set(Mark.Ok, "断网保护已开启。代理断开时会自动断网，不会漏出真实 IP。");
            p.Controls.Add(ok);

            Section next = Card("接下来");
            next.Add(Para(
                "• 右下角盾牌是绿色 √ 就是保护中；单击打开主界面，看出口 IP。\n" +
                "• 桌面上多了「ClashGuard 恢复网络」：断网又打不开托盘时双击它，UAC 点「是」。\n" +
                "• 重启一次 Chrome，WebRTC 防泄漏策略才会生效。\n" +
                "• 建议把断网急救说明拍照存手机。", false, false, next.ContentWidth));
            next.Add(Btn("打开断网急救说明", (s, e) =>
            {
                string f = Paths.RootDir == null ? null : Path.Combine(Paths.RootDir, "docs", "emergency.md");
                if (f == null || !File.Exists(f)) return;
                try { Process.Start("notepad.exe", "\"" + f + "\""); } catch (Exception ex) { App.Log("open emergency: " + ex.Message); }
            }, ButtonKind.Secondary, Theme.GlyphHelp));
            p.Controls.Add(next);

            Section more = Card("可选：破坏性验收 9-11", "想彻底确认「代理挂了不会漏」：模拟出口挂掉、停代理服务、退出界面。期间会短暂断网，每步自动恢复，大约 2-5 分钟。");
            more.Add(Btn("运行破坏性验收 9-11", (s, e) => Run(ScriptAction.Disruptive(), null), ButtonKind.Secondary, Theme.GlyphTasks));
            p.Controls.Add(more);
            return p;
        }
    }
}
