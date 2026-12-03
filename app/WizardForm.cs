using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace ClashGuard
{
    /// <summary>
    /// First-time deploy, the same scripts as a deploy by hand (docs/INSTALL.md), clicked through:
    /// welcome + checks → connection mode → nodes → write profile → service + TUN → kill
    /// switch → done. Every system change goes through the repo's scripts via the runner
    /// window. Until protection is on, ClashGuard opens it on every start; when an earlier
    /// run already wrote the profile, it picks up at 服务和 TUN instead of asking for the
    /// nodes again.
    /// </summary>
    sealed class WizardForm : Form
    {
        /// <summary>A: jump → residential; B: residential only; C: jump only, no residential yet.</summary>
        enum Mode { Chain, Direct, Jump }

        static readonly string[] Steps = { "欢迎", "连接方式", "节点信息", "写入配置", "服务和 TUN", "开启保护", "完成" };
        static readonly string[] Subtitles =
        {
            "先检查这台电脑能不能开始部署，全部打勾后点「开始」。",
            "选海外流量怎么出去。不确定就选 A；还没有住宅就选 B。",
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
        Mode _mode = Mode.Chain;
        JumpNode _j1, _j2;
        Residential _res;
        bool _installed, _deployed;
        string _pendingProfile;
        // An earlier run wrote the profile and stopped before 开启保护: what it wrote, one line.
        string _resume;
        List<string> _fakeOthers; // preview only

        bool UsesJumps { get { return _mode != Mode.Direct; } }
        bool UsesResidential { get { return _mode != Mode.Jump; } }

        // page 0
        StatusLine _p0Location, _p0Verge, _p0Init, _p0Others, _p0Protect;
        FlatButton _p0Winget, _p0Download, _p0InitBtn, _p0StopOthers, _p0OffBtn, _p0Folder;
        Callout _p0Resume;
        Control _p0ResumeRow;
        bool _p0Ok;
        // page 1
        ChoiceCard _rbChain, _rbDirect, _rbJump;
        // page 2
        TextBox _tbJ1, _tbJ2, _tbRes;
        StatusLine _lbJ1, _lbJ2, _lbRes;
        Control _jumpBox, _resBox;
        // page 6
        Callout _p6Jump;
        // page 3
        Label _p3Summary;
        StatusLine _p3Status;
        FlatButton _p3Install;
        // page 4
        StatusLine[] _p4Checks;
        string[] _p4Names;
        StatusLine _p4Hint;
        // 一直过不去: the diagnostics export on the install, TUN and deploy pages
        Control _p3Help, _p4Help, _p5Help;
        DateTime? _p4FailSince;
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
                Dialog.Show(this, "预览模式不执行任何操作（" + a.Title + "）。", "ClashGuard");
                return false;
            }
            return _app.RunAction(a, this, done);
        }

        /// <param name="variant">chain (default), direct, jump, resume (page 0 after an earlier run wrote the profile),
        /// or others (v2rayN / sing-box still running: page 0's check, page 4's hint)</param>
        public static WizardForm Preview(int page, string variant = null)
        {
            var w = new WizardForm(null);
            w._tbJ1.Text = "hysteria2://example-password@hy.example.com:443/?sni=hy.example.com#HY2-Tokyo";
            w._tbJ2.Text = "vless://not-a-uuid@203.0.113.10:443?security=reality";
            w._tbRes.Text = "192.0.2.5:1080:user1:example";
            if (variant == "direct") w.PickMode(Mode.Direct);
            else if (variant == "jump") w.PickMode(Mode.Jump);
            else if (variant == "resume")
            {
                w.PickMode(Mode.Chain);
                w.SetResume("链式代理：跳板「HY2-Tokyo」→ 住宅「ResidentialSOCKS5」");
            }
            else if (variant == "others")
            {
                w.PickMode(Mode.Direct);
                w._fakeOthers = new List<string> { "sing-box", "v2rayN", "xray" };
            }
            else if (variant == "stuck") w._fakeOthers = new List<string>(); // page 4 failing for minutes, page 5 failed
            w.Go(Math.Max(0, Math.Min(page, Steps.Length - 1)));
            if (variant == "stuck" && w._page == 4)
            {
                w._p4FailSince = DateTime.Now.AddMinutes(-2);
                w.RenderTun(new CoreCheck.Readiness { Service = true, Tun = false, Port = true }, w._fakeOthers);
            }
            else if (variant == "stuck" && w._page == 5) w.DeployDone(3);
            if (variant == "stuck" && (w._page == 4 || w._page == 5))
            {
                Control help = w._page == 4 ? w._p4Help : w._p5Help;
                w.Shown += (s, e) => ((ScrollableControl)w._pages[w._page]).ScrollControlIntoView(help);
            }
            else if (w._fakeOthers != null && w._page == 4)
                w.RenderTun(new CoreCheck.Readiness { Service = true, Tun = true, Port = true, EgressDetail = "超时" }, w._fakeOthers);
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
            var side = new Panel { Dock = DockStyle.Left, Width = Ui.Px(200), BackColor = Theme.Rail };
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
            _title = new Label { AutoSize = true, Font = Theme.Title, Location = new Point(Ui.Px(28), Ui.Px(18)) };
            _subtitle = new Label { AutoSize = true, ForeColor = Theme.Muted, Location = new Point(Ui.Px(30), Ui.Px(54)), MaximumSize = new Size(_cw, 0) };
            header.Controls.Add(_title);
            header.Controls.Add(_subtitle);

            _host = new Panel { Dock = DockStyle.Fill, Padding = Ui.Pad(28, 4, 8, 4) };

            var bar = new Panel { Dock = DockStyle.Bottom, Height = Ui.Px(64), BackColor = Theme.Rail };
            var barLine = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border };
            bar.Controls.Add(barLine);
            _cancel = new FlatButton("关闭", ButtonKind.Ghost);
            _next = new FlatButton("下一步", ButtonKind.Primary) { MinimumSize = new Size(Ui.Px(110), 0) };
            _back = new FlatButton("上一步");
            _cancel.Click += (s, e) => Close();
            _next.Click += (s, e) => Next();
            // Picked up after 写入配置: the steps in between were done by the earlier run.
            _back.Click += (s, e) => Go(_resume != null && _page == 4 ? 0 : _page - 1);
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
            if (!_preview) DetectResume();
            Go(0);
            LayoutBar(bar);
        }

        // ------------------------------------------------------------ resume

        /// <summary>
        /// Not deployed yet, and Clash Verge's current profile is one this wizard generated
        /// (an earlier run stopped after 写入配置): offer to go on from 服务和 TUN.
        /// </summary>
        void DetectResume()
        {
            try
            {
                if (File.Exists(Paths.OffScript)) return;
                string err;
                string path = ProfileEditor.CurrentProfilePath(out err);
                if (path == null || !File.Exists(path)) return;
                string first;
                using (var r = new StreamReader(path, Encoding.UTF8)) first = r.ReadLine() ?? "";
                if (!first.StartsWith("# Generated by ClashGuard", StringComparison.Ordinal)) return;
                ProfileEditor ed = ProfileEditor.Load(path);
                if (ed.Problem != null) return;
                var jumps = ed.Jumps.Where(j => !j.Dead).Select(j => "「" + j.Name + "」").ToList();
                string res = ed.Exits.Count == 0 ? "" : "住宅「" + string.Join("」「", ed.Exits.Select(x => x.Name)) + "」";
                if (ed.NoResidential)
                {
                    PickMode(Mode.Jump);
                    SetResume("直连：跳板" + string.Join("", jumps));
                }
                else if (ed.Chain)
                {
                    PickMode(Mode.Chain);
                    SetResume("链式代理：跳板" + string.Join("", jumps) + " → " + res);
                }
                else
                {
                    PickMode(Mode.Direct);
                    SetResume("只用住宅：" + res);
                }
                App.Log("wizard: resume after an earlier run (" + (ed.NoResidential ? "jump" : ed.Chain ? "chain" : "direct") + ")");
            }
            catch (Exception e) { App.Log("wizard resume: " + e.Message); }
        }

        void SetResume(string what)
        {
            _resume = what;
            _installed = what != null;
            if (what != null)
                _p0Resume.Set(Mark.Info, "上次已经把配置写进了 Clash Verge（" + what + "）。\n" +
                                         "下面检查通过后点「继续」，从「服务和 TUN」接着做，不用重新填节点。");
            _p0Resume.Visible = _p0ResumeRow.Visible = what != null;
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
            var page = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
                Padding = Ui.Pad(0, 6, 0, 12),
            };
            Theme.DarkScroll(page);
            return page;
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
            var l = new StatusLine(width > 0 ? width : _cw - Ui.Px(32), Theme.Strong) { AutoHide = false, Margin = Ui.Pad(0, 4, 0, 4), QuietTail = true, TailFont = Theme.Body };
            return l;
        }

        /// <summary>
        /// 一直过不去: export the diagnostics zip (to the desktop) right here, for whoever helps with
        /// the setup. Hidden until the page's step fails, or keeps failing.
        /// </summary>
        Control HelpBox(int width)
        {
            var box = new FlowLayoutPanel
            {
                AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Visible = false,
                Margin = Ui.Pad(0, 14, 0, 0),
            };
            var line = new StatusLine(width) { AutoHide = false, QuietTail = true, TailFont = Theme.Small, Margin = Ui.Pad(0, 0, 0, 6) };
            line.Set(Mark.Info, "一直过不去？导出诊断包，发给帮你部署的人\n他能从包里看到卡在哪一步。包里没有节点密码和地址，公网 IP 只留前两段。");
            box.Controls.Add(line);
            var export = Btn("导出诊断包", null, ButtonKind.Secondary, Theme.GlyphPackage);
            var reveal = Btn("在文件夹中显示", null, ButtonKind.Ghost, Theme.GlyphFolder);
            reveal.Visible = false;
            var result = new StatusLine(width - Ui.Px(24)) { Margin = Ui.Pad(24, 6, 0, 0) };
            result.Set(null, "");
            string zip = null;
            export.Click += (s, e) =>
            {
                if (_app == null) { result.Set(Mark.Ok, "已保存到桌面：ClashGuard-diagnostics-preview.zip"); return; }
                Cursor = Cursors.WaitCursor;
                try
                {
                    zip = _app.ExportDiagnosticsZip();
                    result.Set(Mark.Ok, "已保存到桌面：" + Path.GetFileName(zip));
                    export.Text = "再导出一份";
                    reveal.Visible = true;
                }
                catch (Exception ex)
                {
                    App.Log("diagnostics failed: " + ex);
                    result.Set(Mark.Fail, "导出失败：" + ex.Message);
                }
                finally { Cursor = Cursors.Default; }
            };
            reveal.Click += (s, e) => { if (zip != null) Shell.RevealInExplorer(zip); };
            FlowLayoutPanel row = Row(export, reveal);
            row.Margin = Ui.Pad(24, 0, 0, 0);
            box.Controls.Add(row);
            box.Controls.Add(result);
            return box;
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
            _title.Text = _page == 6 ? "部署完成" : _page == 0 ? (_resume != null ? "欢迎回来" : "欢迎使用 ClashGuard") : Steps[_page];
            string sub = _page == 0 && _resume != null ? Subtitles[0].Replace("「开始」", "「继续」") : Subtitles[_page];
            _subtitle.Text = sub.Length > 0 ? "第 " + (_page + 1) + " 步，共 " + Steps.Length + " 步 · " + sub : "";
            _stepper.Current = _page == 6 && _deployed ? Steps.Length : _page;
            if (_page == 2) { _jumpBox.Visible = UsesJumps; _resBox.Visible = UsesResidential; }
            if (_page == 3) RenderSummary();
            if (_page == 6) _p6Jump.Visible = _mode == Mode.Jump;
            if (_page == 0 || _page == 4) { _poll.Start(); Poll(); }
            else _poll.Stop();
            UpdateButtons();
        }

        void UpdateButtons()
        {
            _back.Visible = _page > 0 && _page < 6;
            _back.Enabled = !_busy && _page > 0 && _page < 6 && !_deployed;
            _next.Text = _page == 6 ? "完成" : _page == 0 ? (_resume != null ? "继续" : "开始") : "下一步";
            bool can;
            switch (_page)
            {
                case 0: can = _p0Ok; break;
                case 2:
                    can = (!UsesResidential || _res != null) &&
                          (!UsesJumps || (_j1 != null && (_tbJ2.Text.Trim().Length == 0 || _j2 != null)));
                    break;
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
            Go(_page == 0 && _resume != null ? 4 : _page + 1);
        }

        void Poll()
        {
            if (_page == 0) RefreshPrepare();
            else if (_page == 4) RefreshTun();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Not deployed yet: ClashGuard brings the wizard back on its next start, so say so.
            if (!_deployed && !_preview && e.CloseReason == CloseReason.UserClosing)
            {
                bool typed = !_installed && (_tbJ1.Text.Trim().Length > 0 || _tbJ2.Text.Trim().Length > 0 || _tbRes.Text.Trim().Length > 0);
                string what = _installed
                    ? "配置已经写进 Clash Verge，但断网保护还没开启，真实 IP 还没有保护。\n下次打开 ClashGuard 会回到这里，从「服务和 TUN」接着做，不用重新填节点。"
                    : "还没部署完，ClashGuard 现在还不能保护这台电脑。\n下次打开 ClashGuard 会回到这里接着做" +
                      (typed ? "（填了的节点信息还没写进配置，到时要重新粘贴）" : "") + "。";
                DialogResult r = Dialog.Show(this, what,
                    "ClashGuard · 先关掉部署向导吗？", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2,
                    "关掉向导", "继续部署");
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
            // An earlier run already wrote the profile (SetResume fills it in).
            _p0Resume = new Callout(_cw) { Visible = false };
            p.Controls.Add(_p0Resume);
            var again = Btn("重新填写节点", (s, e) => { SetResume(null); Go(0); }, ButtonKind.Ghost, Theme.GlyphUndo);
            _p0ResumeRow = Row(again);
            _p0ResumeRow.Margin = Ui.Pad(0, 0, 0, 8);
            _p0ResumeRow.Visible = false;
            p.Controls.Add(_p0ResumeRow);

            Section intro = Card("部署好以后，这台电脑这样上网");
            foreach (string line in new[]
            {
                "国内网站不走代理，速度和平常一样",
                "海外网站全部走你的代理（经过住宅，或者直连跳板）",
                "代理一断开就自动断网，真实 IP 不会漏出去",
            })
            {
                var l = new StatusLine(intro.ContentWidth, Theme.Body) { AutoHide = false, Margin = Ui.Pad(0, 3, 0, 3) };
                l.Set(Mark.Ok, line);
                intro.Add(l);
            }
            p.Controls.Add(intro);

            Section checks = Card("检查环境");
            _p0Location = CheckLine();
            _p0Folder = Btn("打开 ClashGuard 所在文件夹", (s, e) => Shell.Open(Paths.ExeDir), ButtonKind.Secondary, Theme.GlyphFolder);
            _p0Verge = CheckLine();
            _p0Winget = Btn("用 winget 自动安装", (s, e) => RunAndRefresh(ScriptAction.InstallClashVerge()), ButtonKind.Primary);
            _p0Download = Btn("打开下载页（选 x64-setup.exe）", (s, e) => Shell.Open("https://github.com/clash-verge-rev/clash-verge-rev/releases"), ButtonKind.Secondary, Theme.GlyphOpen);
            _p0Init = CheckLine();
            _p0InitBtn = Btn("打开一次 Clash Verge", (s, e) => OpenClashVerge(), ButtonKind.Secondary, Theme.GlyphOpen);
            _p0Others = CheckLine();
            _p0StopOthers = Btn("关掉它们", (s, e) => StopOthers(), ButtonKind.Primary, Theme.GlyphPower);
            _p0Protect = CheckLine();
            _p0OffBtn = Btn("关闭保护", (s, e) => { if (_app == null || _app.ConfirmOff(this)) RunAndRefresh(ScriptAction.Off()); }, ButtonKind.Danger, Theme.GlyphPower);
            checks.Add(_p0Location, Row(_p0Folder), _p0Verge, Row(_p0Winget, _p0Download), _p0Init, Row(_p0InitBtn),
                       _p0Others, Row(_p0StopOthers), _p0Protect, Row(_p0OffBtn));
            p.Controls.Add(checks);

            Section need = Card("还需要准备");
            need.Add(Para(
                "• 跳板节点的分享链接（hysteria2://、vless:// 等），1-2 个\n" +
                "• 住宅 SOCKS5：host、端口、账号、密码\n" +
                "还没有住宅也可以先部署（下一步选「直连」，只走跳板），住宅以后在「管理节点」里加；住宅服务商支持从你的网络直接连的话，也可以不要跳板（选「只用住宅」）。",
                false, false, need.ContentWidth));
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

            // Another proxy client (v2rayN with sing-box's TUN, ...) takes the traffic: 服务和 TUN would
            // never pass. deploy.ps1 stops them too, but only at 开启保护, after that step.
            List<string> others = _fakeOthers ?? CoreCheck.OtherProxyClients();
            string proxy = others.Count == 0 ? CoreCheck.ForeignSystemProxy() : null;
            bool othersOk = others.Count == 0 && proxy == null;
            SetCheck(_p0Others, othersOk,
                others.Count > 0 ? string.Join("、", others) + " 还在运行，会和 Clash Verge 抢网络（后面「服务和 TUN」那步会一直过不去）。点「关掉它们」，或在它的托盘图标上右键 →「退出」" :
                proxy != null ? "系统代理还指向 " + proxy + "（别的代理软件留下的），浏览器会打不开网页。点「清掉系统代理」" :
                "没有别的代理软件（v2rayN 等）在运行");
            _p0StopOthers.Text = others.Count > 0 ? "关掉它们" : "清掉系统代理";
            _p0StopOthers.Parent.Visible = !othersOk;

            LocalState l = Local;
            bool deployed = l != null && l.Deployed;
            bool on = deployed && !l.OffFlag && l.KillSwitchOn;
            SetCheck(_p0Protect, l == null ? (bool?)null : !on,
                l == null ? "正在检查断网保护状态…" :
                on ? "断网保护正在运行。要重新部署，先关闭保护（向导最后会重新开启）。只是加跳板、换住宅、换连接方式的话，用「管理节点」，不用关保护" :
                deployed ? "以前部署过，保护现在是关闭的，可以重新配置" : "还没部署过，可以开始");
            _p0OffBtn.Parent.Visible = on;

            _p0Ok = !restricted && verge != null && init && l != null && !on && othersOk;
            UpdateButtons();
        }

        /// <summary>「关掉它们」 / 「清掉系统代理」 on the welcome page.</summary>
        void StopOthers()
        {
            if (_preview) { Dialog.Show(this, "预览模式不执行任何操作（关掉其他代理软件）。", "ClashGuard"); return; }
            List<string> left = CoreCheck.StopOtherProxyClients();
            // With TUN on, v2rayN / sing-box run as administrator: end them with one UAC prompt.
            if (left.Count > 0 && CoreCheck.KillElevated(left)) left = CoreCheck.StopOtherProxyClients();
            if (left.Count > 0)
                Dialog.Show(this,
                    string.Join("、", left) + " 还在运行（是用管理员权限开的，没能关掉）。\n\n" +
                    "在它的托盘图标上（v2rayN 是右下角的 V 字图标）右键 →「退出」。关掉后这一页会自动打勾。",
                    "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
            RefreshPrepare();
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
                "本机 → 跳板节点 → 住宅 SOCKS5 → 网站\n要跳板节点 + 住宅 SOCKS5。网站看到的是住宅 IP；住宅服务商只看到跳板的 IP，本地网络只看到你在连跳板节点。", _cw)
            { Checked = true, Margin = Ui.Pad(0, 0, 0, 10) };
            _rbDirect = new ChoiceCard("C. 只用住宅（不用跳板）",
                "本机 → 住宅 SOCKS5 → 网站\n只要住宅 SOCKS5，前提是服务商支持从你的网络直接连住宅。SOCKS5 本身不加密：账号密码和你访问的域名会明文经过本地网络，住宅服务商能看到你的真实 IP，跨境 SOCKS5 也更容易被干扰、断流。", _cw)
            { Margin = Ui.Pad(0, 0, 0, 10) };
            _rbJump = new ChoiceCard("B. 直连（不用住宅）",
                "本机 → 跳板节点 → 网站\n只要跳板节点，不用住宅。网站看到的是跳板的 IP（一般是机房 IP，不是住宅 IP），看重 IP 的网站可能会区别对待。断网保护照样有效；以后有了住宅，在「管理节点」里加上就变成链式代理，不用重新部署。", _cw)
            { Margin = Ui.Pad(0, 0, 0, 10) };
            _rbChain.Click += (s, e) => PickMode(Mode.Chain);
            _rbDirect.Click += (s, e) => PickMode(Mode.Direct);
            _rbJump.Click += (s, e) => PickMode(Mode.Jump);
            p.Controls.Add(_rbChain);
            p.Controls.Add(_rbJump);
            p.Controls.Add(_rbDirect);
            p.Controls.Add(Para("不确定就选 A；还没买住宅，选 B。", true));
            return p;
        }

        void PickMode(Mode mode)
        {
            if (_mode != mode) _installed = false;
            _mode = mode;
            _rbChain.Checked = mode == Mode.Chain;
            _rbDirect.Checked = mode == Mode.Direct;
            _rbJump.Checked = mode == Mode.Jump;
            if (_page == 1) UpdateButtons();
        }

        /// <summary>The -Mode of deploy.ps1 and acceptance.ps1.</summary>
        string ModeArg { get { return _mode == Mode.Direct ? "direct" : _mode == Mode.Jump ? "jump" : "chain"; } }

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
            _resBox = res;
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
            _p3Help = HelpBox(what.ContentWidth);
            _p3Status.Set(null, "");
            what.Add(_p3Status);
            what.Add(_p3Help);
            p.Controls.Add(what);
            return p;
        }

        void RenderSummary()
        {
            var sb = new StringBuilder();
            sb.AppendLine("连接方式：" + (_mode == Mode.Chain ? "链式代理（本机 → 跳板 → 住宅 → 网站）" :
                                          _mode == Mode.Direct ? "只用住宅（本机 → 住宅 → 网站）" : "直连（本机 → 跳板 → 网站，不用住宅）"));
            if (UsesJumps)
            {
                if (_j1 != null) sb.AppendLine("跳板 1：" + _j1.Summary);
                if (_j2 != null) sb.AppendLine("跳板 2：" + _j2.Summary);
            }
            if (UsesResidential && _res != null) sb.AppendLine("住宅：" + _res.Summary);
            if (_mode == Mode.Jump) sb.AppendLine("住宅：还没有，以后在「管理节点」里加");
            _p3Summary.Text = sb.ToString().TrimEnd();
            if (!_installed) _p3Status.Set(null, "");
        }

        void Status3(string text, bool? ok)
        {
            _p3Status.Set(ok == null ? Mark.Wait : Marks.Of(ok), text);
            if (ok != false) _p3Help.Visible = false;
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
            if (UsesJumps)
            {
                jumps.Add(_j1);
                if (_j2 != null) jumps.Add(_j2);
            }
            string yaml;
            try { yaml = ProfileBuilder.Build(UsesJumps, jumps, UsesResidential ? _res : null); }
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
                DialogResult r = Dialog.Show(this,
                    "写配置前需要先退出 Clash Verge（装了服务的话，内核和网络不受影响）。\n现在退出吗？",
                    "ClashGuard", MessageBoxButtons.OKCancel, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1,
                    "退出 Clash Verge", "取消");
                if (r != DialogResult.OK)
                {
                    foreach (Process p in gui) p.Dispose();
                    DeletePending();
                    FailInstall("已取消：Clash Verge 还开着。", false);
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
                    FailInstall(note + "写入没成功（退出码 " + (code.HasValue ? code.Value.ToString() : "无") + "）。执行窗口里有具体报错，改好后再点一次「检查并写入」。");
                }
            });
            if (!started)
            {
                DeletePending();
                FailInstall("没能开始写入：另一个操作还在运行。等它跑完再点一次「检查并写入」。", false);
            }
        }

        void FailInstall(string message, bool help = true)
        {
            _busy = false;
            _p3Install.Enabled = true;
            Status3(message, false);
            _p3Help.Visible = help;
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
            _p4Help = HelpBox(checks.ContentWidth);
            checks.Add(_p4Help);
            p.Controls.Add(checks);
            return p;
        }

        void RefreshTun()
        {
            if (_fakeOthers != null) return; // preview "others": the faked result stays
            if (Interlocked.CompareExchange(ref _p4Busy, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                CoreCheck.Readiness r = null;
                List<string> others = null;
                try { r = CoreCheck.Ready(); others = CoreCheck.OtherProxyClients(); }
                catch { }
                finally { Interlocked.Exchange(ref _p4Busy, 0); }
                if (r == null || IsDisposed) return;
                try { BeginInvoke((Action)(() => RenderTun(r, others ?? new List<string>()))); } catch (InvalidOperationException) { }
            });
        }

        void RenderTun(CoreCheck.Readiness r, List<string> others)
        {
            bool[] ok = { r.Service, r.Tun, r.Port, r.Rules, r.Egress };
            // What to do, under the first check that failed only: the later ones mostly fail because of it.
            string[] fix =
            {
                "在 Clash Verge：设置 → 虚拟网卡模式 → 安装服务，弹出 UAC 时点「是」。",
                "在 Clash Verge 设置里打开「虚拟网卡模式」开关。刚装完服务的话，要再打开一次。",
                "Clash Verge 没打开，或者内核还没启动：点上面的「打开 Clash Verge」，等它启动完。",
                "第一次下载要几十秒，先等一会儿。一直没有的话，在 Clash Verge「规则」页手动更新。",
                UsesJumps
                    ? "多半是节点信息不对：在 Clash Verge「代理」页看 Jump 组节点的延迟。要改节点，点「上一步」回到「节点信息」重新写入。"
                    : "在 Clash Verge「代理」页看 Overseas 组住宅的延迟。一直不通，多半是服务商不支持从你的网络直连住宅（跨境 SOCKS5 常被干扰），可以回到「连接方式」改用链式代理，或者先用直连（只走跳板）。",
            };
            bool told = false;
            for (int i = 0; i < ok.Length; i++)
            {
                string name = _p4Names[i];
                if (i == 4 && !r.Egress && r.EgressDetail.Length > 0) name += "：" + r.EgressDetail;
                if (!ok[i] && !told)
                {
                    name += "\n" + (others.Count > 0 ? string.Join("、", others) + " 还在运行，占着网络。按下面的提示先关掉它。" : fix[i]);
                    told = true;
                }
                SetCheck(_p4Checks[i], ok[i], name);
            }
            string hint = "";
            if (!r.All && others.Count > 0)
                hint = string.Join("、", others) + " 还在运行，它的虚拟网卡和系统代理会抢走 Clash Verge 的网络，规则集下载不了、外网也不通。" +
                       "在它的托盘图标上右键 →「退出」（v2rayN 是右下角的 V 字图标），或者点「上一步」回到第 1 步点「关掉它们」。";
            _p4Hint.Set(hint.Length > 0 ? Mark.Info : Mark.None, hint);
            // Still failing after 45 seconds of checks: offer the diagnostics.
            if (r.All) _p4FailSince = null;
            else if (_p4FailSince == null) _p4FailSince = DateTime.Now;
            _p4Help.Visible = !r.All && (DateTime.Now - _p4FailSince.Value).TotalSeconds >= 45;
            _p4Ok = r.All;
            UpdateButtons();
        }

        // ------------------------------------------------------------ 5. deploy

        Control BuildDeploy()
        {
            FlowLayoutPanel p = Page();
            Section what = Card("开启断网保护", "会弹一次管理员确认（UAC），大约 1-2 分钟。");
            what.Add(Para("会做这些：停掉 v2rayN / sing-box、清掉系统代理 → 备份客户端配置 → Chrome WebRTC 策略 → 断网保护（WFP 过滤规则：只放行 TUN、代理内核和局域网，其余一律拦截，开机时就生效；不改 Windows 防火墙）→ 自愈任务 → 验收 1-8、12。", true, false, what.ContentWidth));
            var safe = new StatusLine(what.ContentWidth) { AutoHide = false };
            safe.Set(Mark.Ok, "任何一步失败都会自动回滚，网络保持可用。");
            what.Add(safe);
            _p5Deploy = Btn("开始部署", (s, e) => Deploy(), ButtonKind.Primary, Theme.GlyphShield);
            _p5Deploy.Margin = Ui.Pad(0, 8, 0, 4);
            what.Add(_p5Deploy);
            _p5Status = new StatusLine(what.ContentWidth) { Margin = Ui.Pad(0, 10, 0, 0), QuietTail = true };
            _p5Status.Set(null, "");
            what.Add(_p5Status);
            _p5Help = HelpBox(what.ContentWidth);
            what.Add(_p5Help);
            p.Controls.Add(what);
            return p;
        }

        void Deploy()
        {
            _busy = true;
            _p5Deploy.Enabled = false;
            UpdateButtons();
            _p5Status.Set(Mark.Wait, "正在部署，进度看执行窗口…");
            _p5Help.Visible = false;
            bool started = Run(ScriptAction.On(ModeArg), DeployDone);
            if (!started)
            {
                _busy = false;
                _p5Deploy.Enabled = true;
                _p5Status.Set(Mark.Warn, "没能开始：另一个操作还在运行\n等它跑完（看执行窗口），再点一次「开始部署」。");
                UpdateButtons();
            }
        }

        void DeployDone(int? code)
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
            if (code == null) _p5Status.Set(Mark.Warn, "没有开始：管理员确认（UAC）里没点「是」\n再点一次「开始部署」，弹出确认时点「是」。");
            else
            {
                _p5Status.Set(Mark.Fail, "部署没有全部成功（退出码 " + code + "）\n执行窗口里标红的就是没过的那一项。只是个别验收没过的话，保护可能已经开着，可以在主界面确认；改好后再点一次「开始部署」。");
                _p5Help.Visible = true;
            }
            UpdateButtons();
        }

        // ------------------------------------------------------------ 6. done

        Control BuildDone()
        {
            FlowLayoutPanel p = Page();
            var ok = new Callout(_cw);
            ok.Set(Mark.Ok, "断网保护已开启。代理断开时会自动断网，不会漏出真实 IP。");
            p.Controls.Add(ok);
            _p6Jump = new Callout(_cw) { Visible = false };
            _p6Jump.Set(Mark.Info, "现在是直连（只走跳板），网站看到的是跳板的 IP。有了住宅以后：主界面「管理节点」→「住宅出口」里粘贴住宅，点「添加为新出口」，再点「保存并生效」，就变成链式代理：本机 → 跳板 → 住宅 → 网站。");
            p.Controls.Add(_p6Jump);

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
