using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace ClashGuard
{
    /// <summary>
    /// The main window (tray icon click): an ordinary window that can be resized and
    /// maximized and remembers where it was. The side bar on the left switches what the
    /// right shows, all in this one window: the overview (verdict, the three sites' scores,
    /// what each site sees, the protection switch with what keeps it running and the DNS and
    /// WebRTC leak checks), 验收 (the last runs of the tests, each test by name), the three
    /// sites' own pages, 管理节点, 遇到问题 (offline steps and the diagnostics zip) and
    /// settings (部署向导 and 恢复到部署前 among them). Narrow, the side bar shrinks to icons
    /// and the overview stacks.
    /// </summary>
    sealed class StatusForm : Form
    {
        readonly TrayApp _app;
        readonly SideBar _side;
        readonly Panel _pages;            // right of the side bar: one page shown at a time
        readonly ScrollPanel _scroll;     // the overview page
        readonly Timer _relayout;
        readonly ToolTip _tips = NewTips();                           // side bar (built once)
        ToolTip _pageTips;                                             // the overview (replaced with it)

        static ToolTip NewTips()
        {
            var t = new ToolTip { InitialDelay = 400 };
            Theme.Tips(t);
            return t;
        }

        // side bar (built once; collapses to icons when the window is narrow)
        PictureBox _logo;
        Label _brand, _ver, _sitesLabel, _proxyLabel;
        NavItem _navUpdate;
        Section _histCard;
        HistoryView _history;
        Release _previewUpdate; // preview only: as if a check had found one
        NavItem _navHome, _navAccept, _navTask, _navWizard, _navNodes, _navVerge, _navHelp, _navSettings;
        readonly List<NavItem> _navSites = new List<NavItem>();
        readonly Dictionary<NavItem, string> _navTips = new Dictionary<NavItem, string>();
        bool _collapsed, _sideDone;
        bool _taskOn, _wizardOn;          // whether 执行中 / 部署向导 are in the side bar (Visible reads false until shown)

        // the pages other than the overview (made when first opened)
        Control _current;
        readonly Dictionary<string, WebPage> _webPages = new Dictionary<string, WebPage>();
        FormHost _nodesHost, _wizardHost, _runnerHost;
        Control _runnerBack;              // what was shown when the run started; shown again when it closes
        CardPage _nodesError, _helpPage, _settingsPage, _acceptPage;
        string _diagZip, _diagError;

        // the overview, built for the current width (see Build)
        FlowLayoutPanel _main;
        FlowLayoutPanel _banner, _notice;
        Callout _noticeText;
        HeroCard _hero;
        RouteMap _route;
        PictureBox _icon;
        Label _headline, _advice, _checked;
        FlatButton _refresh, _hide;
        StatTile _kSuper, _kPure, _kTrust;
        SourceRow _rOverseas, _rClaude, _rType, _rDomestic;
        Section _exitCard, _protCard;     // side by side when wide: kept the same height
        bool _sideBySide;
        Panel _protRow;
        Label _protTitle, _protText;
        ToggleSwitch _toggle;
        FlatButton _deploy;
        StatusLine[] _states;
        StatusLine _dnsLine, _rtcLine;    // 防泄漏: DNS and WebRTC
        string _runShown;                 // the test runs the 验收 page shows (rebuilt when they change)
        int _w;

        // The last Render arguments, drawn again after a rebuild.
        LocalState _l;
        ExitState _x;
        Verdict _v;
        bool _busy, _restricted;
        string _exitNotice;

        bool _hideIps;

        static readonly string[] StateRows = { "虚拟网卡（TUN）", "Clash Verge 服务", "自愈任务" };

        // ------------------------------------------------------------ the sites

        // What IPSuper's report shows, read from the page once it has rendered (its own
        // lookup API is guarded against bots, so the app never calls it directly).
        // Opened with its own ?ip= link it looks the exit up by itself; until a lookup has
        // finished the card holds placeholders and no IP address.
        const string IpSuperProbe =
            "(function(){function t(s){var e=document.querySelector(s);return e?(e.innerText||'').replace(/\\s+/g,' ').trim():'';}" +
            "var m=t('.basic-info-card').match(/IP\\s*地址[^0-9a-fA-F:]{0,16}([0-9]{1,3}(?:\\.[0-9]{1,3}){3}|[0-9a-fA-F]{0,4}:[0-9a-fA-F:]+)/);if(!m)return null;" +
            "return JSON.stringify({score:t('.score-center-text'),badge:t('.score-sidebar .status-badge')||t('.status-badge'),threats:t('.threat-num'),ip:m[1]});})()";

        static readonly WebSite SiteSuper = new WebSite
        {
            Key = "ipsuper", Name = "IPSuper", Host = "ipsuper.com", Url = "https://ipsuper.com/", Glyph = Theme.GlyphShield, Tint = Theme.Info,
            Blurb = "打开就查当前海外出口，结果记到概览。汇总 IPQualityScore、Scamalytics、AbuseIPDB、IP2Location 等多个库",
            Probe = IpSuperProbe,
        };

        static readonly WebSite SitePure = new WebSite
        {
            Key = "ippure", Name = "IPPure", Host = "ippure.com", Url = "https://ippure.com/", Glyph = Theme.GlyphDiagnostic, Tint = Theme.Good,
            Blurb = "IPPure 风险系数（越小越干净）、住宅还是机房、原生还是广播 IP",
            Zoom = 0.7, // its ad columns cover the report below about 1400 px
        };

        static readonly WebSite SiteCoffee = new WebSite
        {
            Key = "netcoffee", Name = "ip.net.coffee", Host = "ip.net.coffee", Url = "https://ip.net.coffee/claude/", Glyph = Theme.GlyphGlobe,
            Tint = Color.FromArgb(217, 119, 87),
            Blurb = "Claude 信任评分、VPN / 代理 / 滥用检测、DNS 和 WebRTC 泄漏",
            // Its page reports the IPs it found (the domestic one too) back to the site; not from here.
            Block = new[] { "https://ip.net.coffee/api/session*" },
        };

        static readonly WebSite[] Sites = { SiteSuper, SitePure, SiteCoffee };

        /// <summary>IPSuper's own link for a report on the current overseas exit (its page offers the same).</summary>
        string SuperUrl()
        {
            ExitInfo o = _x == null ? null : _x.Overseas;
            return o != null && o.Ok && !string.IsNullOrEmpty(o.Ip) ? SiteSuper.Url + "?ip=" + Uri.EscapeDataString(o.Ip) : null;
        }

        static int Pad { get { return Ui.Px(24); } }
        static int Gap { get { return Ui.Px(16); } }
        static int MinContent { get { return Ui.Px(440); } }
        static int MaxContent { get { return Ui.Px(1200); } }
        static int SideWide { get { return Ui.Px(216); } }
        static int SideNarrow { get { return Ui.Px(64); } }

        static string BoundsPath { get { return Path.Combine(Paths.DataDir, "window.txt"); } }
        static string HideIpsPath { get { return Path.Combine(Paths.DataDir, "hide-ip.on"); } }

        public StatusForm(TrayApp app)
        {
            _app = app;
            Text = "ClashGuard";
            Theme.Window(this);
            StartPosition = FormStartPosition.Manual;
            MinimumSize = SizeFromClientSize(new Size(SideNarrow + MinContent + Pad * 2 + SystemInformation.VerticalScrollBarWidth, Ui.Px(640)));
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Size want = SizeFromClientSize(Ui.Size(1140, 800));
            Size = new Size(Math.Min(want.Width, wa.Width - Ui.Px(40)), Math.Min(want.Height, wa.Height - Ui.Px(40)));
            try { _hideIps = File.Exists(HideIpsPath); } catch { }

            _pages = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            _scroll = new ScrollPanel { Dock = DockStyle.Fill, AutoScrollMargin = new Size(0, Pad) };
            _pages.Controls.Add(_scroll);
            _current = _scroll;
            _side = new SideBar { Dock = DockStyle.Left, Width = SideWide };
            // (docked in reverse order: the side bar takes the left edge, the pages the rest)
            Controls.Add(_pages);
            Controls.Add(_side);
            BuildSide();
            _side.Resize += (s, e) => LayoutSide();

            // Dragging the edge resizes many times a second: rebuild once it pauses.
            _relayout = new Timer { Interval = 120 };
            _relayout.Tick += (s, e) => { _relayout.Stop(); LayoutNow(); };
            LayoutNow();
        }

        // ------------------------------------------------------------ side bar

        void BuildSide()
        {
            _logo = new PictureBox { Size = Ui.Size(32, 32), SizeMode = PictureBoxSizeMode.Zoom, Image = Icons.Draw(Theme.Accent, Glyph.Check, Ui.Px(32)), BackColor = Color.Transparent };
            _brand = new Label { Text = "ClashGuard", AutoSize = true, Font = Theme.H2, ForeColor = Theme.Text, BackColor = Color.Transparent };
            _ver = new Label { Text = "版本 " + App.Version, AutoSize = true, Font = Theme.Small, ForeColor = Theme.Faint, BackColor = Color.Transparent };
            _side.Controls.Add(_logo);
            _side.Controls.Add(_brand);
            _side.Controls.Add(_ver);

            _navHome = Nav(Theme.GlyphDashboard, "概览", "状态、三个网站的评分、各网站看到的出口、断网保护和防泄漏", ShowOverview);
            _navHome.Selected = true;
            _navAccept = Nav(Theme.GlyphTasks, "验收", "逐项检查保护是否到位：最近一次的结果，运行验收 1-8、12（不断网）和 9-11（会短暂断网）", OpenAcceptancePage);
            // shown while a script run is open (运行验收, 关闭 / 开启保护, 恢复, 部署)
            _navTask = Nav(Theme.GlyphPlay, "执行中", "正在执行或刚执行完的操作", () => { if (_runnerHost != null) Show(_runnerHost); });
            _navTask.Visible = false;
            // shown until deployed, and while the wizard is open (otherwise it is in 设置)
            _navWizard = Nav(Theme.GlyphRocket, "部署向导", "第一次使用：一步步把这台电脑配置好", OpenWizard);
            _navWizard.Visible = false;

            _sitesLabel = GroupLabel("IP 检测");
            foreach (WebSite site in Sites)
            {
                WebSite s = site;
                NavItem n = Nav(s.Glyph, s.Name, s.Blurb, () => OpenSite(s.Key));
                n.Tint = s.Tint;
                n.Tag = s.Key;
                _navSites.Add(n);
            }

            _proxyLabel = GroupLabel("代理");
            _navNodes = Nav(Theme.GlyphSwitch, "管理节点", "换住宅、加跳板、切换线路、测速", OpenNodes);
            _navVerge = Nav(Theme.GlyphOpen, "Clash Verge", "打开 Clash Verge 自己的窗口：节点延迟、连接和日志", () => { if (_app != null) _app.OpenClashVerge(); });

            _navHelp = Nav(Theme.GlyphHelp, "遇到问题", "断网了怎么办（按顺序的应急步骤）、导出诊断包", OpenHelp);
            _navHelp.Tint = Theme.Warn;
            _navSettings = Nav(Theme.GlyphSettings, "设置", "开机自启、IP 变动提醒、检查更新、部署向导、恢复到部署前、关于、退出", OpenSettings);
            // shown while a newer release is out
            _navUpdate = Nav(Theme.GlyphDownload, "更新", "有新版本：从 GitHub 下载并替换，完成后自动重新打开", () => { if (_app != null) _app.StartUpdate(this); });
            _navUpdate.Tint = Theme.Good;
            _navUpdate.Visible = false;
        }

        /// <summary>Preview only: the overview scrolled to its end.</summary>
        public void PreviewScrollToEnd() { _scroll.AutoScrollPosition = new Point(0, _scroll.DisplayRectangle.Height); }

        /// <summary>Preview only: as if a check had found <paramref name="r"/>.</summary>
        public void PreviewUpdate(Release r) { _previewUpdate = r; LayoutSide(); }

        /// <summary>A check found a newer release (or none): the side bar's 更新 and the 设置 page follow.</summary>
        public void UpdateChanged()
        {
            LayoutSide();
            if (_settingsPage != null && _current == _settingsPage) _settingsPage.Rebuild();
        }

        Label GroupLabel(string text)
        {
            var l = new Label { Text = text, AutoSize = true, Font = Theme.Small, ForeColor = Theme.Faint, BackColor = Color.Transparent };
            _side.Controls.Add(l);
            return l;
        }

        NavItem Nav(char glyph, string text, string tip, Action click)
        {
            var n = new NavItem(glyph, text);
            if (click != null) n.Click += (s, e) => click();
            _navTips[n] = tip;
            _side.Controls.Add(n);
            return n;
        }

        IEnumerable<NavItem> AllNav { get { return _navTips.Keys; } }

        void LayoutSide()
        {
            int sw = _side.Width;
            int x = Ui.Px(10), w = sw - x * 2;
            int y = Ui.Px(18);
            _brand.Visible = _ver.Visible = _sitesLabel.Visible = _proxyLabel.Visible = !_collapsed;
            if (_collapsed) _logo.Location = new Point((sw - _logo.Width) / 2, y);
            else
            {
                _logo.Location = new Point(Ui.Px(22), y);
                _brand.Location = new Point(_logo.Right + Ui.Px(10), y - Ui.Px(2));
                _ver.Location = new Point(_brand.Left + Ui.Px(1), _brand.Bottom);
            }
            y = _logo.Bottom + Ui.Px(20);
            Place(_navHome, x, ref y, w);
            _navWizard.Visible = _wizardOn;
            _navTask.Visible = _taskOn;
            if (_wizardOn) Place(_navWizard, x, ref y, w);
            Place(_navAccept, x, ref y, w);
            if (_taskOn) Place(_navTask, x, ref y, w);
            Group(_sitesLabel, x, ref y);
            foreach (NavItem n in _navSites) Place(n, x, ref y, w);
            Group(_proxyLabel, x, ref y);
            Place(_navNodes, x, ref y, w);
            Place(_navVerge, x, ref y, w);
            // 遇到问题 and 设置 sit at the bottom (below the rest when the window is short)
            Release update = _app != null ? _app.UpdateAvailable : _previewUpdate;
            _navUpdate.Visible = update != null;
            if (update != null) _navUpdate.Text = "更新到 " + update.Tag;
            int bottom = Math.Max(y + Ui.Px(12), _side.Height - Ui.Px(14) - Ui.Px(40) * (update != null ? 3 : 2));
            if (update != null) Place(_navUpdate, x, ref bottom, w);
            Place(_navHelp, x, ref bottom, w);
            Place(_navSettings, x, ref bottom, w);
            foreach (KeyValuePair<NavItem, string> t in _navTips)
                _tips.SetToolTip(t.Key, _collapsed ? t.Key.Text + "：" + t.Value : t.Value);
            _side.Invalidate();
        }

        void Group(Label label, int x, ref int y)
        {
            if (_collapsed) { y += Ui.Px(10); return; }
            y += Ui.Px(8);
            label.Location = new Point(x + Ui.Px(14), y);
            y = label.Bottom + Ui.Px(4);
        }

        void Place(NavItem n, int x, ref int y, int w)
        {
            n.Collapsed = _collapsed;
            n.Bounds = new Rectangle(x, y, w, Ui.Px(38));
            y += Ui.Px(40);
        }

        // ------------------------------------------------------------ pages

        /// <summary>Shows <paramref name="page"/> right of the side bar and selects its entry there.</summary>
        void Show(Control page)
        {
            if (page == null || page.IsDisposed) page = _scroll;
            if (!_pages.Controls.Contains(page))
            {
                page.Dock = DockStyle.Fill;
                page.Visible = false;
                _pages.Controls.Add(page);
            }
            _pages.SuspendLayout();
            page.Visible = true;
            page.BringToFront();
            foreach (Control c in _pages.Controls) if (c != page) c.Visible = false;
            _pages.ResumeLayout(true);
            _current = page;

            NavItem nav = NavFor(page);
            foreach (NavItem n in AllNav) n.Selected = n == nav;
            Text = nav == null || nav == _navHome ? "ClashGuard" : "ClashGuard · " + nav.Text;

            var web = page as WebPage;
            if (web != null && Visible) web.Load();
            var cards = page as CardPage;
            if (cards != null) cards.Relayout();
            if (page == _scroll) Arrange();
        }

        NavItem NavFor(Control page)
        {
            if (page == _scroll) return _navHome;
            var web = page as WebPage;
            if (web != null) return _navSites.FirstOrDefault(n => (string)n.Tag == web.Info.Key);
            if (page == _nodesHost || page == _nodesError) return _navNodes;
            if (page == _wizardHost) return _navWizard;
            if (page == _runnerHost) return _navTask;
            if (page == _helpPage) return _navHelp;
            if (page == _acceptPage) return _navAccept;
            if (page == _settingsPage) return _navSettings;
            return null;
        }

        public void ShowOverview()
        {
            Show(_scroll);
            _scroll.AutoScrollPosition = Point.Empty;
            Arrange();
        }

        public WebPage OpenSite(string key)
        {
            WebPage page;
            if (!_webPages.TryGetValue(key, out page))
            {
                WebSite site = Sites.First(s => s.Key == key);
                page = new WebPage(site);
                if (site.Probe != null) page.Probed += OnProbed;
                if (site == SiteSuper) page.StartUrl = SuperUrl;
                _webPages[key] = page;
            }
            Show(page);
            return page;
        }

        /// <summary>Sets <paramref name="f"/> into the window; when it closes, <paramref name="closed"/> runs and the page goes.</summary>
        FormHost Host(Form f, Action closed)
        {
            var host = new FormHost(f);
            f.FormClosed += (s, e) =>
            {
                bool run = host == _runnerHost;
                if (closed != null) closed();
                if (_current == host) Show(run ? Back() : _scroll);
                // (still inside the form's own close: take the page down afterwards)
                BeginInvoke(new Action(() =>
                {
                    _pages.Controls.Remove(host);
                    host.Dispose();
                }));
            };
            return host;
        }

        Control Back()
        {
            Control b = _runnerBack;
            return b != null && !b.IsDisposed && _pages.Controls.Contains(b) ? b : _scroll;
        }

        public void OpenNodes()
        {
            if (_nodesHost != null && !_nodesHost.IsDisposed) { Show(_nodesHost); return; }
            string err = "预览模式没有配置文件。";
            string path = _app != null ? ProfileEditor.CurrentProfilePath(out err) : null;
            if (path == null)
            {
                // the reason, in place of the page (Clash Verge missing, no profile yet...)
                if (_nodesError != null) { _pages.Controls.Remove(_nodesError); _nodesError.Dispose(); }
                string reason = err;
                _nodesError = new CardPage("管理节点", null)
                {
                    Fill = (col, w) =>
                    {
                        var c = new Callout(w);
                        c.Set(Mark.Info, reason);
                        col.Controls.Add(c);
                        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = Padding.Empty };
                        var retry = new FlatButton("重试", ButtonKind.Primary, Theme.GlyphRefresh);
                        retry.Click += (s, e) => OpenNodes();
                        var verge = new FlatButton("打开 Clash Verge", ButtonKind.Secondary, Theme.GlyphOpen);
                        verge.Click += (s, e) => { if (_app != null) _app.OpenClashVerge(); };
                        row.Controls.Add(retry);
                        row.Controls.Add(verge);
                        col.Controls.Add(row);
                    },
                };
                Show(_nodesError);
                return;
            }
            OpenNodes(new NodesForm(_app, path));
        }

        /// <summary>管理节点 with a form made elsewhere (previews).</summary>
        public void OpenNodes(NodesForm f)
        {
            if (_nodesError != null) { _pages.Controls.Remove(_nodesError); _nodesError.Dispose(); _nodesError = null; }
            _nodesHost = Host(f, () => { _nodesHost = null; if (_app != null) _app.RefreshNow(); });
            Show(_nodesHost);
            f.Show();
        }

        public void OpenWizard() { OpenWizard(null); }

        /// <summary>部署向导; <paramref name="f"/> is for previews.</summary>
        public void OpenWizard(WizardForm f)
        {
            if (_wizardHost != null && !_wizardHost.IsDisposed) { Show(_wizardHost); return; }
            f = f ?? new WizardForm(_app);
            _wizardHost = Host(f, () => { _wizardHost = null; ShowWizardNav(); if (_app != null) _app.RefreshNow(); });
            ShowWizardNav();
            Show(_wizardHost);
            f.Show();
        }

        /// <summary>部署向导 in the side bar: until deployed (the first thing to do), and while it is open.</summary>
        void ShowWizardNav()
        {
            bool show = _wizardHost != null || (_l != null && !_l.Deployed);
            if (show == _wizardOn) return;
            _wizardOn = show;
            LayoutSide();
        }

        /// <summary>A script run: shown here until it is closed, then back to what was shown before.</summary>
        public void OpenRunner(RunnerForm r)
        {
            if (_runnerHost != null && !_runnerHost.IsDisposed && _runnerHost.Form == r) { Show(_runnerHost); return; }
            _runnerBack = _current == _runnerHost ? Back() : _current;
            if (_runnerBack == _wizardHost && _wizardHost != null) r.CloseText = "返回部署向导";
            else if (_runnerBack != _scroll) r.CloseText = "返回";
            _runnerHost = Host(r, () =>
            {
                _runnerHost = null;
                _taskOn = false;
                LayoutSide();
            });
            _navTask.Text = r.Action.Title;
            _navTips[_navTask] = r.Action.Title + "：正在执行或刚执行完";
            _taskOn = true;
            LayoutSide();
            Show(_runnerHost);
            r.Show();
        }

        void OpenAcceptance()
        {
            if (_runnerHost != null && !_runnerHost.IsDisposed && ((RunnerForm)_runnerHost.Form).Action.Key == "acceptance" &&
                ((RunnerForm)_runnerHost.Form).Busy)
            {
                Show(_runnerHost);
                return;
            }
            if (_app != null) _app.RunAcceptance(this);
        }

        // ------------------------------------------------------------ 验收

        public void OpenAcceptancePage()
        {
            if (_acceptPage == null)
                _acceptPage = new CardPage("验收", "逐项检查断网保护和防泄漏是否到位。结果和完整日志都只留在这台电脑上。") { Fill = FillAcceptance };
            else _acceptPage.Rebuild();
            Show(_acceptPage);
        }

        /// <summary>A run of the given key is open and not finished.</summary>
        bool RunBusy(string key)
        {
            var r = _runnerHost != null && !_runnerHost.IsDisposed ? _runnerHost.Form as RunnerForm : null;
            return r != null && r.Action.Key == key && r.Busy;
        }

        static readonly int[] QuietTests = { 1, 2, 3, 4, 5, 6, 7, 8, 12 };
        static readonly int[] DisruptiveTests = { 9, 10, 11 };

        void FillAcceptance(FlowLayoutPanel col, int w)
        {
            bool scripts = Paths.ScriptsDir != null;

            LastRun r = LastRun.Read();
            var right = new List<Control>();
            if (r != null)
            {
                string log = r.LogPath;
                right.Add(Btn("看日志", ButtonKind.Ghost, Theme.GlyphLog, () => Shell.Open(log)));
            }
            bool busy = RunBusy("acceptance");
            FlatButton run = Btn(busy ? "查看进度" : "运行验收", ButtonKind.Primary, Theme.GlyphTasks, OpenAcceptance);
            run.Enabled = scripts;
            right.Add(run);
            var quiet = new Section(w, "验收 1-8、12", null, right.ToArray());
            int cw = quiet.ContentWidth;
            quiet.Add(Ui.Text("不会断网，约 1 分钟，普通权限就能跑。检查 Clash Verge 的设置和分流规则、国内外各自的出口、DNS、断网保护的过滤规则和自愈任务，以及海外 UDP（WebRTC、QUIC）。",
                cw, Theme.Muted, Ui.Pad(0, 0, 0, 10)));
            FillRun(quiet, cw, r, QuietTests, "还没跑过：点右上角的「运行验收」。");
            col.Controls.Add(quiet);

            LastRun d = LastRun.ReadDisruptive();
            right.Clear();
            if (d != null)
            {
                string log = d.LogPath;
                right.Add(Btn("看日志", ButtonKind.Ghost, Theme.GlyphLog, () => Shell.Open(log)));
            }
            bool dBusy = RunBusy("disruptive");
            FlatButton dRun = Btn(dBusy ? "查看进度" : "运行 9-11…", ButtonKind.Secondary, Theme.GlyphTasks, () =>
            {
                if (RunBusy("disruptive")) Show(_runnerHost);
                else if (_app != null) _app.RunDisruptive(this);
            });
            dRun.Enabled = scripts;
            right.Add(dRun);
            var hard = new Section(w, "破坏性验收 9-11", null, right.ToArray()) { Margin = Padding.Empty };
            hard.Add(Ui.Text("故意制造故障：出口挂掉、代理服务停掉、Clash Verge 界面退出，看程序会不会绕过代理、用真实 IP 上网。大约 2-5 分钟，期间会短暂断网，每一步都会自动恢复；要管理员确认。",
                cw, Theme.Muted, Ui.Pad(0, 0, 0, 10)));
            FillRun(hard, cw, d, DisruptiveTests, "还没跑过。部署向导的最后一步也可以跑。");
            col.Controls.Add(hard);
        }

        /// <summary>The summary of one run (only the given tests), then each of those tests by name.</summary>
        void FillRun(Section s, int w, LastRun r, int[] numbers, string none)
        {
            List<TestResult> tests = r == null ? new List<TestResult>() : r.Tests.Where(t => numbers.Contains(t.Number)).ToList();
            if (r == null) s.Add(Line(w, Mark.None, none));
            else
            {
                int pass = tests.Count(t => t.State == "PASS"), fail = tests.Count(t => t.State == "FAIL");
                string[] skipped = tests.Where(t => t.State == "SKIP").Select(t => t.Number.ToString()).ToArray();
                string when = When(r.Time);
                if (r.Running) s.Add(Line(w, Mark.Wait, "正在运行…（" + when + " 开始）"));
                else
                    s.Add(Line(w, fail > 0 ? Mark.Fail : r.Finished ? Mark.Ok : Mark.Warn,
                        when + " · " + (fail > 0 ? "失败 " + fail + " 项，通过 " + pass + " 项" : "通过 " + pass + " 项") +
                        (skipped.Length > 0 ? "，跳过 " + string.Join("、", skipped) : "") + (r.Finished ? "" : "（没跑完）")));
            }
            s.Add(Divider(w));
            foreach (int n in numbers)
            {
                TestResult t = tests.FirstOrDefault(v => v.Number == n);
                string name = RunnerForm.TestName(n);
                string text = n + ". " + (name.Length > 0 ? name : "测试 " + n);
                Mark m;
                if (t == null) { m = Mark.None; if (r != null && !r.Running) text += "\n这次没有结果"; }
                else if (t.State == "PASS") m = Mark.Ok;
                else if (t.State == "FAIL") { m = Mark.Fail; if (t.Detail.Length > 0) text += "\n" + M(t.Detail); }
                else { m = Mark.Warn; text += "\n跳过" + (t.Detail.Length > 0 ? "：" + M(t.Detail) : ""); }
                StatusLine line = Line(w, m, text);
                line.Margin = Ui.Pad(0, 2, 0, 4);
                s.Add(line);
            }
        }

        /// <summary>The side bar's 验收 turns red while a run failed; the page follows new results.</summary>
        void DrawAcceptance()
        {
            LastRun r = LastRun.Read(), d = LastRun.ReadDisruptive();
            bool failed = (r != null && !r.Running && r.Tests.Any(t => t.State == "FAIL" && QuietTests.Contains(t.Number))) ||
                          (d != null && !d.Running && d.Tests.Any(t => t.State == "FAIL"));
            Color tint = failed ? Theme.Bad : Theme.Muted;
            if (_navAccept.Tint != tint) { _navAccept.Tint = tint; _navAccept.Invalidate(); }
            string key = RunKey(r) + "#" + RunKey(d) + "#" + _hideIps + RunBusy("acceptance") + RunBusy("disruptive") + (Paths.ScriptsDir != null);
            if (key == _runShown) return;
            _runShown = key;
            if (_acceptPage != null && _current == _acceptPage) _acceptPage.Rebuild();
        }

        static string RunKey(LastRun r)
        {
            return r == null ? "none" : r.LogPath + "|" + r.Finished + "|" + r.Running + "|" + string.Join(",", r.Tests.Select(t => t.Number + t.State));
        }

        // ------------------------------------------------------------ 遇到问题: 断网了怎么办, 导出诊断包

        public void OpenHelp()
        {
            if (_helpPage == null)
                _helpPage = new CardPage("遇到问题", "开着 ClashGuard 完全上不了网时，按顺序试 1-4；别的问题，导出诊断包发给帮你看的人。") { Fill = FillHelp };
            else _helpPage.Rebuild();
            Show(_helpPage);
        }

        /// <summary>遇到问题, scrolled to 导出诊断包; with <paramref name="exportNow"/> it exports one right away.</summary>
        public void OpenDiagnostics(bool exportNow)
        {
            OpenHelp();
            if (exportNow) ExportDiagnostics();
            else _helpPage.ScrollToEnd();
        }

        void ExportDiagnostics()
        {
            if (_app == null) { _diagZip = "ClashGuard-diagnostics-preview.zip"; _diagError = null; }
            else
            {
                Cursor = Cursors.WaitCursor;
                try
                {
                    _diagZip = _app.ExportDiagnosticsZip();
                    _diagError = null;
                }
                catch (Exception e)
                {
                    App.Log("diagnostics failed: " + e);
                    _diagZip = null;
                    _diagError = e.Message;
                }
                finally { Cursor = Cursors.Default; }
            }
            _helpPage.Rebuild();
            _helpPage.ScrollToEnd(); // the result is at the bottom
        }

        void FillDiagnostics(FlowLayoutPanel col, int w)
        {
            var what = new Section(w, "导出诊断包") { Margin = Padding.Empty };
            int cw = what.ContentWidth;
            what.Add(Ui.Text("出问题时把它发给帮你看的人，或者附在 GitHub Issues 里。包里有断网保护规则、防火墙、TUN、Clash Verge 服务和自愈任务的状态，出口检测的结果，最近几次验收和执行的日志。",
                cw, Theme.Text, Ui.Pad(0, 0, 0, 6)));
            what.Add(Ui.Text("不含节点配置；密码、节点地址、用户名已替换，公网 IP 只保留前两段。发出去前可以先解压看一眼。",
                cw, Theme.Muted, Ui.Pad(0, 0, 0, 12)));
            if (_diagZip != null || _diagError != null)
            {
                var c = new Callout(cw);
                if (_diagZip != null) c.Set(Mark.Ok, "已保存到桌面：" + Path.GetFileName(_diagZip));
                else c.Set(Mark.Fail, "导出失败：" + _diagError);
                what.Add(c);
            }
            var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = Padding.Empty };
            row.Controls.Add(Btn(_diagZip == null ? "导出到桌面" : "再导出一份", ButtonKind.Primary, Theme.GlyphPackage, ExportDiagnostics));
            if (_diagZip != null)
            {
                string zip = _diagZip;
                row.Controls.Add(Btn("在文件夹中显示", ButtonKind.Secondary, Theme.GlyphFolder, () => Shell.RevealInExplorer(zip)));
                row.Controls.Add(Btn("打开 GitHub Issues", ButtonKind.Ghost, Theme.GlyphLink, () => Shell.Open(Paths.RepoUrl + "/issues")));
            }
            foreach (Control b in row.Controls) b.Margin = Ui.Pad(0, 0, 8, 0);
            what.Add(row);
            col.Controls.Add(what);
        }

        void FillHelp(FlowLayoutPanel col, int w)
        {
            col.Controls.Add(Ui.Text("断网了怎么办", w, Theme.Muted, Ui.Pad(2, 0, 0, 8), Theme.Strong));
            LocalState l = _l;
            bool canOff = l != null && l.Deployed && !l.OffFlag;
            Step(col, w, "1", "打开 Clash Verge，等 1 分钟", "代理恢复以后，网络会自己回来。",
                Btn("打开 Clash Verge", ButtonKind.Primary, Theme.GlyphOpen, () => { if (_app != null) _app.OpenClashVerge(); }));
            Step(col, w, "2", "还不行：关闭断网保护",
                canOff ? "会弹管理员确认（UAC），点「是」。ClashGuard 的过滤规则会删掉，代理断开时程序会直接用真实 IP 上网。"
                       : l == null ? "正在检查保护状态…" : !l.Deployed ? "还没部署，断网不是 ClashGuard 造成的。" : "断网保护已经关了。",
                canOff ? Btn("关闭断网保护…", ButtonKind.Danger, Theme.GlyphPower, () => { if (_app != null) _app.TurnOff(this); }) : null);
            bool shortcut = File.Exists(Shell.EmergencyShortcutPath);
            Step(col, w, "3", "这个程序打不开时", "双击桌面上的「ClashGuard 恢复网络」，在弹窗里点「是」。它不依赖托盘程序。",
                Btn(shortcut ? "重新创建桌面快捷方式" : "在桌面创建快捷方式", ButtonKind.Secondary, Theme.GlyphLink,
                    () => { if (_app != null) _app.CreateShortcut(true); _helpPage.Rebuild(); }));
            string doc = Path.Combine(Paths.ExeDir, "docs", "emergency.md");
            Step(col, w, "4", "都不行", "照着应急说明里的手动步骤做；可以先用手机热点查资料。",
                Btn("打开应急说明", ButtonKind.Secondary, Theme.GlyphLog, () => Shell.Open(File.Exists(doc) ? doc : Paths.RepoUrl + "/blob/main/docs/emergency.md")));
            col.Controls.Add(Ui.Text("其他问题", w, Theme.Muted, Ui.Pad(2, 12, 0, 8), Theme.Strong));
            FillDiagnostics(col, w);
        }

        static FlatButton Btn(string text, ButtonKind kind, char glyph, Action click)
        {
            var b = new FlatButton(text, kind, glyph) { Margin = Padding.Empty };
            b.Click += (s, e) => click();
            return b;
        }

        static void Step(FlowLayoutPanel col, int w, string n, string title, string text, Control action)
        {
            var s = new Section(w);
            var row = new Panel { Width = s.ContentWidth, Margin = Padding.Empty };
            // the step number in a round badge
            var num = new Pill(n, Theme.Accent, Theme.AccentSoft2, Theme.Strong) { AutoSize = false, Padding = Padding.Empty, Margin = Padding.Empty };
            num.Size = Ui.Size(28, 28);
            num.Location = Point.Empty;
            int tx = Ui.Px(44);
            int aw = action != null ? action.Width + Ui.Px(16) : 0;
            var t = new Label { Text = title, AutoSize = true, Font = Theme.H2, Location = new Point(tx, Ui.Px(2)), UseMnemonic = false };
            var d = Ui.Text(text, s.ContentWidth - tx - aw, Theme.Muted, Padding.Empty);
            row.Controls.Add(num);
            row.Controls.Add(t);
            row.Controls.Add(d);
            d.Location = new Point(tx, t.Bottom + Ui.Px(4));
            int h = Math.Max(d.Bottom, Ui.Px(28));
            if (action != null)
            {
                row.Controls.Add(action);
                action.Location = new Point(s.ContentWidth - action.Width, Math.Max(0, (h - action.Height) / 2));
                h = Math.Max(h, action.Bottom);
            }
            row.Height = h;
            s.Add(row);
            col.Controls.Add(s);
        }

        // ------------------------------------------------------------ 设置

        public void OpenSettings()
        {
            if (_settingsPage == null) _settingsPage = new CardPage("设置", null) { Fill = FillSettings };
            else _settingsPage.Rebuild();
            Show(_settingsPage);
        }

        void FillSettings(FlowLayoutPanel col, int w)
        {
            var general = new Section(w, "常规");
            bool auto = _app != null && _app.AutostartOn;
            var autoT = new ToggleSwitch { Checked = auto };
            autoT.Click += (s, e) => { if (_app != null) { _app.ToggleAutostart(); autoT.Checked = _app.AutostartOn; } };
            general.Add(Setting(general.ContentWidth, "开机自动启动", "登录 Windows 后自动在托盘运行，持续检查保护和出口。", autoT, false));
            var alertT = new ToggleSwitch { Checked = _app == null || _app.IpAlertOn };
            alertT.Click += (s, e) => { if (_app != null) { _app.ToggleIpAlert(); alertT.Checked = _app.IpAlertOn; } };
            general.Add(Setting(general.ContentWidth, "海外出口 IP 变了就提醒", "住宅服务商换了 IP，或者在 Clash Verge 里选了别的节点时弹通知；在「管理节点」里自己换的不提醒。", alertT, false));
            var updT = new ToggleSwitch { Checked = _app == null || _app.UpdateCheckOn };
            updT.Click += (s, e) => { if (_app != null) { _app.ToggleUpdateCheck(); updT.Checked = _app.UpdateCheckOn; } };
            general.Add(Setting(general.ContentWidth, "自动检查更新", "每天看一次 GitHub 上有没有新版本，有就在左边和托盘菜单里提示。只连接 GitHub，不发送这台电脑的任何信息。", updT, false));
            bool shortcut = File.Exists(Shell.EmergencyShortcutPath);
            general.Add(Setting(general.ContentWidth, "桌面「恢复网络」快捷方式",
                (shortcut ? "已经在桌面上。" : "桌面上还没有。") + "托盘程序打不开时，双击它关闭断网保护。",
                Btn(shortcut ? "重新创建" : "创建", ButtonKind.Secondary, Theme.GlyphLink, () => { if (_app != null) _app.CreateShortcut(true); _settingsPage.Rebuild(); }), true));
            col.Controls.Add(general);

            var deploy = new Section(w, "部署");
            int dw = deploy.ContentWidth;
            FlatButton wizard = Btn("打开部署向导", ButtonKind.Secondary, Theme.GlyphRocket, OpenWizard);
            wizard.Enabled = Paths.ScriptsDir != null;
            deploy.Add(Setting(dw, "部署向导", "换了电脑环境，或者想从头配置时用。只是加跳板、换住宅的话，用「管理节点」就行。", wizard, false));
            bool canRestore = _app == null || _app.RestoreAvailable;
            FlatButton restoreBtn = Btn("恢复到部署前…", ButtonKind.Danger, Theme.GlyphUndo, () => { if (_app != null) _app.ConfirmRestore(this); });
            restoreBtn.Enabled = canRestore;
            deploy.Add(Setting(dw, "恢复到部署前",
                "删除 ClashGuard 的过滤规则和自愈任务（旧版改过的防火墙也恢复原样），Clash Verge 配置换回部署前的备份（原来用 v2rayN 的会切回去）。只想临时关掉保护，用概览里的开关就够了。" +
                (canRestore ? "" : "\n没有找到部署前的备份。"), restoreBtn, true));
            col.Controls.Add(deploy);

            var about = new Section(w, "关于") { Margin = Padding.Empty };
            Release upd = _app != null ? _app.UpdateAvailable : _previewUpdate;
            FlatButton check = upd != null
                ? Btn("更新到 " + upd.Tag, ButtonKind.Primary, Theme.GlyphDownload, () => { if (_app != null) _app.StartUpdate(this); })
                : Btn("检查更新", ButtonKind.Secondary, Theme.GlyphRefresh, () => { if (_app != null) _app.CheckForUpdate(true, this); });
            about.Add(Setting(about.ContentWidth, "ClashGuard " + App.Version + " · MIT 许可",
                upd != null ? "GitHub 上有新版本 " + upd.Tag + "。更新会替换程序文件夹里的文件，节点和设置都保留。" : "新版本发布在 GitHub 上；更新会替换程序文件夹里的文件，节点和设置都保留。",
                check, false));
            about.Add(Ui.Text("程序：" + Paths.ExeDir + "\n数据：" + Paths.DataDir, about.ContentWidth, Theme.Muted, Ui.Pad(0, 0, 0, 12)));
            var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, MaximumSize = new Size(about.ContentWidth, 0), Margin = Padding.Empty };
            row.Controls.Add(Btn("GitHub 主页", ButtonKind.Secondary, Theme.GlyphLink, () => Shell.Open(Paths.RepoUrl)));
            row.Controls.Add(Btn("程序文件夹", ButtonKind.Ghost, Theme.GlyphFolder, () => Shell.Open(Paths.ExeDir)));
            row.Controls.Add(Btn("数据文件夹", ButtonKind.Ghost, Theme.GlyphFolder, () => Shell.Open(Paths.DataDir)));
            row.Controls.Add(Btn("退出 ClashGuard", ButtonKind.Ghost, Theme.GlyphCancel, () => { if (_app != null) _app.Quit(); }));
            foreach (Control b in row.Controls) b.Margin = Ui.Pad(0, 0, 8, 0);
            about.Add(row);
            col.Controls.Add(about);
        }

        /// <summary>A setting: name and what it does on the left, its switch or button on the right.</summary>
        static Panel Setting(int w, string title, string text, Control right, bool last)
        {
            var row = new Panel { Width = w, Margin = Padding.Empty };
            int rw = right.Width + Ui.Px(24);
            var t = new Label { Text = title, AutoSize = true, Font = Theme.Strong, Location = new Point(0, Ui.Px(10)), UseMnemonic = false };
            var d = Ui.Text(text, w - rw, Theme.Muted, Padding.Empty);
            row.Controls.Add(t);
            row.Controls.Add(d);
            d.Location = new Point(0, t.Bottom + Ui.Px(3));
            int h = d.Bottom + Ui.Px(12);
            row.Controls.Add(right);
            right.Location = new Point(w - right.Width, (h - right.Height) / 2);
            row.Height = h;
            if (!last)
                row.Paint += (s, e) => { using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, row.Height - 1, row.Width, row.Height - 1); };
            return row;
        }

        // ------------------------------------------------------------ IPSuper's result

        /// <summary>What the IPSuper page showed: kept (with the IP it was for) so the overview can show it later.</summary>
        void OnProbed(WebPage page, string json)
        {
            try
            {
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                Func<string, string> get = k => { object o; return d.TryGetValue(k, out o) && o != null ? o.ToString().Trim() : ""; };
                var r = new IpSuperResult { Time = DateTime.Now, Score = get("score"), Badge = get("badge"), Threats = get("threats"), Ip = get("ip") };
                if (r.Score.Length == 0 || r.ScoreValue < 0) return;
                // Another IP looked up in the page is not this exit's result.
                ExitInfo exit = _x == null ? null : _x.Overseas;
                if (exit != null && exit.Ok && !string.IsNullOrEmpty(exit.Ip) && r.Ip != exit.Ip) return;
                IpSuperResult.Last = r;
                r.Save();
                App.Log("ipsuper " + r.Score + " " + r.Badge + " threats=" + r.Threats);
                if (_v != null) Draw();
            }
            catch (Exception e) { App.Log("ipsuper probe: " + e.Message); }
        }

        // ------------------------------------------------------------ layout

        void Measure(out bool collapsed, out int w)
        {
            collapsed = ClientSize.Width < Ui.Px(940);
            int side = collapsed ? SideNarrow : SideWide;
            int avail = ClientSize.Width - side - Pad * 2 - SystemInformation.VerticalScrollBarWidth;
            w = Math.Max(MinContent, Math.Min(avail, MaxContent));
            w -= w % Ui.Px(8); // fewer rebuilds while dragging
        }

        /// <summary>Collapses or widens the side bar, rebuilds the overview when its width changes, then centers it.</summary>
        public void LayoutNow()
        {
            bool collapsed;
            int w;
            Measure(out collapsed, out w);
            if (!_sideDone || collapsed != _collapsed)
            {
                _sideDone = true;
                _collapsed = collapsed;
                _side.Width = collapsed ? SideNarrow : SideWide;
                LayoutSide();
            }
            if (_main == null || w != _w)
            {
                Build(w);
                if (_v != null) Draw();
            }
            Arrange();
            var cards = _current as CardPage;
            if (cards != null) cards.Relayout();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_scroll == null || WindowState == FormWindowState.Minimized) return;
            if (!Visible) { LayoutNow(); return; }
            Arrange();
            _relayout.Stop();
            _relayout.Start();
        }

        void Build(int w)
        {
            _w = w;
            _runShown = null;
            bool three = w >= Ui.Px(540);      // the three scores side by side
            bool wide = w >= Ui.Px(700);       // the two cards under them side by side
            int colW = wide ? (w - Gap) / 2 : w;

            _scroll.SuspendLayout();
            if (_icon != null && _icon.Image != null) _icon.Image.Dispose();
            foreach (Control c in _scroll.Controls.Cast<Control>().ToArray()) c.Dispose();
            _scroll.Controls.Clear();
            // A tooltip keeps every control it was given: start a new one with the new page.
            if (_pageTips != null) _pageTips.Dispose();
            _pageTips = NewTips();
            _scroll.AutoScrollPosition = Point.Empty;

            _main = Column();

            // Shown only when antivirus is boxing the exe in (see TrayApp.Restricted).
            _banner = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Ui.Pad(0, 0, 0, 8), Visible = false };
            var bannerText = new Callout(w);
            bannerText.Set(Mark.Warn, TrayApp.RestrictedText);
            bannerText.Margin = Ui.Pad(0, 0, 0, 4);
            var bannerLink = new FlatButton("打开 ClashGuard 所在文件夹", ButtonKind.Ghost, Theme.GlyphFolder) { Margin = Padding.Empty };
            bannerLink.Click += (s, e) => Shell.Open(Paths.ExeDir);
            _banner.Controls.Add(bannerText);
            _banner.Controls.Add(bannerLink);
            _main.Controls.Add(_banner);

            // Shown when the overseas exit IP changed without a switch in 管理节点, until dismissed.
            _notice = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Ui.Pad(0, 0, 0, 8), Visible = false };
            _noticeText = new Callout(w) { Margin = Ui.Pad(0, 0, 0, 4) };
            var noticeRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Padding.Empty };
            var noticeOk = new FlatButton("知道了", ButtonKind.Ghost, Theme.GlyphCheck) { Margin = Ui.Pad(0, 0, 4, 0) };
            noticeOk.Click += (s, e) => { if (_app != null) _app.DismissExitNotice(); };
            var noticeNodes = new FlatButton("打开管理节点", ButtonKind.Ghost, Theme.GlyphSwitch) { Margin = Padding.Empty };
            noticeNodes.Click += (s, e) => OpenNodes();
            noticeRow.Controls.Add(noticeOk);
            noticeRow.Controls.Add(noticeNodes);
            _notice.Controls.Add(_noticeText);
            _notice.Controls.Add(noticeRow);
            _main.Controls.Add(_notice);

            // the verdict, with 隐藏 IP / 立即检查 and when it was checked (laid out in LayoutHero once the text is known)
            _hero = new HeroCard { Width = w, Height = Ui.Px(100), Margin = new Padding(0, 0, 0, Gap) };
            _icon = new PictureBox { Size = Ui.Size(40, 40), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent };
            _headline = new Label { AutoSize = true, Font = Theme.Display, BackColor = Color.Transparent, UseMnemonic = false };
            _route = new RouteMap { Width = w - Ui.Px(48) };
            _advice = new Label { AutoSize = true, ForeColor = Theme.Text2, BackColor = Color.Transparent, UseMnemonic = false };
            _checked = new Label { AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, BackColor = Color.Transparent };
            _refresh = new FlatButton("立即检查", ButtonKind.Ghost, Theme.GlyphRefresh) { Margin = Padding.Empty };
            _refresh.Click += (s, e) => { if (_app != null) _app.RefreshNow(); };
            _hide = new FlatButton(_hideIps ? "显示 IP" : "隐藏 IP", ButtonKind.Ghost, _hideIps ? Theme.GlyphView : Theme.GlyphHide) { Margin = Padding.Empty };
            _hide.Click += (s, e) => ToggleHideIps();
            _pageTips.SetToolTip(_hide, "把界面上的 IP 打码，方便截图");
            _hero.Controls.Add(_icon);
            _hero.Controls.Add(_headline);
            _hero.Controls.Add(_advice);
            _hero.Controls.Add(_checked);
            _hero.Controls.Add(_hide);
            _hero.Controls.Add(_refresh);
            _hero.Controls.Add(_route);
            _main.Controls.Add(_hero);

            // the three sites' scores, IPSuper first, in one card; each opens its site's page
            int per = three ? 3 : 1;
            var figures = new Card { Padding = Ui.Pad(4, 4, 4, 4), Margin = new Padding(0, 0, 0, Gap) };
            int inner = w - figures.Padding.Horizontal;
            int tw = inner / per;
            _kSuper = SiteTile(SiteSuper, "IPSuper 安全分", tw, "查看报告");
            _kSuper.HigherIsBetter = true;
            _kPure = SiteTile(SitePure, "IPPure 纯净度", tw, "打开");
            _kTrust = SiteTile(SiteCoffee, "Claude 信任评分", tw, "打开");
            _kTrust.HigherIsBetter = true;
            StatTile[] tiles = { _kSuper, _kPure, _kTrust };
            int th = tiles[0].Height;
            for (int i = 0; i < tiles.Length; i++)
            {
                int c = i % per, r = i / per;
                tiles[i].Flat = true;
                tiles[i].DividerLeft = c > 0;
                tiles[i].DividerTop = r > 0;
                tiles[i].Width = c == per - 1 ? inner - tw * (per - 1) : tw;
                tiles[i].Location = new Point(figures.Padding.Left + c * tw, figures.Padding.Top + r * th);
                figures.Controls.Add(tiles[i]);
            }
            figures.Size = new Size(w, figures.Padding.Vertical + th * ((tiles.Length + per - 1) / per));
            _pageTips.SetToolTip(_kSuper, "IPSuper 综合安全分：汇总多个 IP 库加权得出，0-100，越大越好（80 以上安全，50 以下危险）。它的查询接口有防机器人校验，程序不直接调：点开在右边打开它的页面（自动查当前出口），这里会记下结果");
            _pageTips.SetToolTip(_kPure, "IPPure 风险系数：0-100，越小越干净（my.ippure.com 公开接口）。点开在右边看 ippure.com");
            _pageTips.SetToolTip(_kTrust, "ip.net.coffee 的 Claude 信任评分：0-100，越大越可信，也查 VPN、代理、Tor、滥用记录。点开在右边看它的 Claude 检测页");
            _main.Controls.Add(figures);

            // what each site sees
            int lw = LabelWidth(new[] { "海外网站", "国内网站", "IP 类型" }, Theme.Body, new[] { "IPPure · ip-api", "Cloudflare" }, Theme.Small);
            _exitCard = new Section(colW, "各网站看到的出口") { Margin = Padding.Empty };
            int cw = _exitCard.ContentWidth;
            _rOverseas = Row(_exitCard, cw, lw, "海外网站", "Cloudflare");
            _rClaude = Row(_exitCard, cw, lw, "Claude", "claude.ai");
            _rType = Row(_exitCard, cw, lw, "IP 类型", "IPPure · ip-api");
            _rDomestic = Row(_exitCard, cw, lw, "国内网站", "ipip.net");
            _rDomestic.Last = true;
            _pageTips.SetToolTip(_rType, "住宅还是机房：IPPure 和 ip-api.com 各查一次。原生 IP = 注册地和所在国家一致；广播 IP = 从别的地区宣告过来的");

            // the protection switch, what keeps it running, the DNS and WebRTC leak checks
            _protCard = new Section(colW) { Margin = Padding.Empty };
            int pw = _protCard.ContentWidth;
            _protRow = new Panel { Width = pw, Margin = Padding.Empty };
            _protTitle = new Label { Text = "断网保护", AutoSize = true, Font = Theme.H2, Location = new Point(0, 0) };
            _protText = new Label { AutoSize = true, ForeColor = Theme.Muted, MaximumSize = new Size(pw - Ui.Px(64), 0), UseMnemonic = false };
            _toggle = new ToggleSwitch();
            _toggle.Click += (s, e) => { if (_app != null) _app.ToggleProtection(this); };
            _deploy = new FlatButton("开始部署", ButtonKind.Primary, Theme.GlyphPlay) { Visible = false, Margin = Padding.Empty };
            _deploy.Click += (s, e) => { if (_app != null) _app.ToggleProtection(this); };
            _protRow.Controls.Add(_protTitle);
            _protRow.Controls.Add(_protText);
            _protRow.Controls.Add(_toggle);
            _protRow.Controls.Add(_deploy);
            _protCard.Add(_protRow);
            _protCard.Add(Divider(pw));
            _states = new StatusLine[StateRows.Length];
            int slw = LabelWidth(StateRows.Concat(new[] { "DNS", "WebRTC" }), Theme.Body, new string[0], Theme.Small);
            for (int i = 0; i < StateRows.Length; i++) _states[i] = AddRow(_protCard, StateRows[i], slw);
            _protCard.Add(Divider(pw));

            var leakHead = new Panel { Width = pw, Height = Ui.Px(32), Margin = Ui.Pad(0, 0, 0, 2) };
            leakHead.Controls.Add(new Label { Text = "防泄漏", AutoSize = true, Font = Theme.Strong, Location = new Point(0, Ui.Px(7)) });
            var recheck = new FlatButton("网页复查", ButtonKind.Ghost, Theme.GlyphGlobe) { Margin = Padding.Empty };
            recheck.Click += (s, e) => OpenSite(SiteCoffee.Key);
            _pageTips.SetToolTip(recheck, "在右边打开 ip.net.coffee 的检测页，它也查 DNS 和 WebRTC 泄漏");
            recheck.Location = new Point(pw - recheck.Width, (leakHead.Height - recheck.Height) / 2);
            leakHead.Controls.Add(recheck);
            _protCard.Add(leakHead);
            _dnsLine = AddRow(_protCard, "DNS", slw);
            _rtcLine = AddRow(_protCard, "WebRTC", slw);
            _dnsLine.QuietTail = _rtcLine.QuietTail = true;
            _pageTips.SetToolTip(_dnsLine, "DNS 泄漏测试（bash.ws，每 30 分钟一次）：经代理访问几个一次性域名，看是哪些 DNS 服务器去解析了它们，国内的 DNS 服务器出现就是泄漏。" +
                                           "另外用一个随机域名确认本机 DNS 由 Clash 接管（fake-ip），查询不会直接发给运营商。");
            _pageTips.SetToolTip(_rtcLine, "每 5 分钟经虚拟网卡向海外 STUN 服务器发请求（浏览器的 WebRTC、QUIC 就这样走 UDP），国内 STUN 作对照：海外只该看到住宅出口，或者没有响应。" +
                                           "另外检查部署时给 Chrome 设的 WebRTC 策略。");

            _sideBySide = wide;
            if (wide)
            {
                var cols = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Padding.Empty };
                _exitCard.Margin = new Padding(0, 0, Gap, 0);
                cols.Controls.Add(_exitCard);
                cols.Controls.Add(_protCard);
                _main.Controls.Add(cols);
            }
            else
            {
                _protCard.Margin = new Padding(0, 0, 0, Gap);
                _main.Controls.Add(_protCard);
                _main.Controls.Add(_exitCard);
            }

            // the last day: when it was protected, cut off, leaking; how often the exit IP changed
            _histCard = new Section(w, "过去 24 小时", "绿色保护中，橙色断网（保护起作用），红色漏 IP，灰色是 ClashGuard 没运行或电脑在睡眠。指着色条看具体时间。")
            {
                Margin = new Padding(0, Gap, 0, 0),
            };
            _history = new HistoryView(_histCard.ContentWidth);
            _histCard.Add(_history);
            _main.Controls.Add(_histCard);

            _scroll.Controls.Add(_main);
            _scroll.ResumeLayout(true);
        }

        StatTile SiteTile(WebSite site, string label, int width, string link)
        {
            var t = new StatTile(site.Glyph, label, width) { Tint = site.Tint, Link = link };
            t.Click += (s, e) => OpenSite(site.Key);
            return t;
        }

        static FlowLayoutPanel Column()
        {
            return new FlowLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Margin = Padding.Empty,
            };
        }

        /// <summary>Centers the overview in the area right of the side bar.</summary>
        void Arrange()
        {
            if (_main == null) return;
            int avail = _scroll.Width - Pad * 2 - SystemInformation.VerticalScrollBarWidth;
            int x = Pad + Math.Max(0, (avail - _w) / 2);
            Point o = _scroll.AutoScrollPosition;
            _main.Location = new Point(o.X + x, o.Y + Pad);
        }

        /// <summary>
        /// Side by side, the two cards under the scores end on the same line: the shorter one
        /// grows to the taller one's height (again whenever what they show changes).
        /// </summary>
        void Balance()
        {
            if (!_sideBySide || _exitCard == null) return;
            var free = new Size(_exitCard.Width, 0);
            _exitCard.MinimumSize = free;
            _protCard.MinimumSize = free;
            int h = Math.Max(_exitCard.GetPreferredSize(Size.Empty).Height, _protCard.GetPreferredSize(Size.Empty).Height);
            _exitCard.MinimumSize = new Size(free.Width, h);
            _protCard.MinimumSize = new Size(free.Width, h);
        }

        /// <summary>The label column for rows: the widest label in its font, and some room after it.</summary>
        static int LabelWidth(IEnumerable<string> labels, Font font, IEnumerable<string> small, Font smallFont)
        {
            int w = 0;
            foreach (string t in labels) w = Math.Max(w, TextRenderer.MeasureText(t, font).Width);
            foreach (string t in small) w = Math.Max(w, TextRenderer.MeasureText(t, smallFont).Width);
            return w + Ui.Px(20);
        }

        static SourceRow Row(Section s, int width, int labelWidth, string what, string source)
        {
            var r = new SourceRow(width, what, source, labelWidth);
            s.Add(r);
            return r;
        }

        /// <summary>One label / value row in a section.</summary>
        static StatusLine AddRow(Section s, string label, int lw)
        {
            var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Ui.Pad(0, 4, 0, 4) };
            row.Controls.Add(new Label { Text = label, AutoSize = false, Width = lw, Height = Ui.Px(20), ForeColor = Theme.Muted, Margin = Padding.Empty, TextAlign = ContentAlignment.TopLeft });
            var v = new StatusLine(s.ContentWidth - lw) { AutoHide = false, Margin = Padding.Empty };
            v.Set(Mark.Wait, "检查中…");
            row.Controls.Add(v);
            s.Add(row);
            return v;
        }

        /// <summary>A thin line between the parts of a card.</summary>
        static Panel Divider(int width)
        {
            return new Panel { Width = width, Height = 1, BackColor = Theme.Border, Margin = Ui.Pad(0, 12, 0, 12) };
        }

        // ------------------------------------------------------------ window

        /// <summary>Shows the window where it was last time (or centered), maximized if it was.</summary>
        public void ShowRestored()
        {
            bool max = false;
            try
            {
                string[] p = File.Exists(BoundsPath) ? File.ReadAllText(BoundsPath).Split(' ') : new string[0];
                int x, y, w, h;
                if (p.Length >= 5 && int.TryParse(p[0], out x) && int.TryParse(p[1], out y) && int.TryParse(p[2], out w) && int.TryParse(p[3], out h))
                {
                    var r = new Rectangle(x, y, Math.Max(w, MinimumSize.Width), Math.Max(h, MinimumSize.Height));
                    // Only where a screen still is (a monitor may be gone): its title bar must be reachable.
                    var grip = new Rectangle(r.X + Ui.Px(40), r.Y, Math.Max(1, r.Width - Ui.Px(80)), Ui.Px(30));
                    if (Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(grip)))
                    {
                        Bounds = r;
                        max = p[4] == "1";
                    }
                    else Center();
                }
                else Center();
            }
            catch { Center(); }
            Show();
            if (max) WindowState = FormWindowState.Maximized;
        }

        void Center()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
        }

        void SaveBounds()
        {
            if (!IsHandleCreated || WindowState == FormWindowState.Minimized) return;
            Rectangle b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            try
            {
                File.WriteAllText(BoundsPath, b.X + " " + b.Y + " " + b.Width + " " + b.Height + " " +
                                              (WindowState == FormWindowState.Maximized ? "1" : "0"));
            }
            catch { }
        }

        FormWindowState _lastState = FormWindowState.Normal;

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            SaveBounds();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (WindowState != _lastState)
            {
                _lastState = WindowState;
                if (Visible) SaveBounds();
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ActiveControl = null; // the switch would otherwise open with a focus ring
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            // A web page's browser takes a lot of memory: free it while the window is hidden.
            if (!Visible) foreach (WebPage p in _webPages.Values) p.Unload();
            else
            {
                var web = _current as WebPage;
                if (web != null) web.Load();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveBounds();
            // Closing the window only hides it; the tray keeps running (and so does a script run).
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                if (_app != null) _app.WindowClosed();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _relayout.Dispose();
                _tips.Dispose();
                if (_pageTips != null) _pageTips.Dispose();
                if (_logo != null && _logo.Image != null) _logo.Image.Dispose();
            }
            base.Dispose(disposing);
        }

        void ToggleHideIps()
        {
            _hideIps = !_hideIps;
            try
            {
                if (_hideIps) File.WriteAllText(HideIpsPath, "");
                else File.Delete(HideIpsPath);
            }
            catch { }
            ShowHideButton();
            _runShown = null;
            if (_v != null) Draw();
        }

        void ShowHideButton()
        {
            _hide.Text = _hideIps ? "显示 IP" : "隐藏 IP";
            _hide.Glyph = _hideIps ? Theme.GlyphView : Theme.GlyphHide;
        }

        /// <summary>For previews: mask the IPs without touching the saved setting.</summary>
        public void PreviewHideIps(bool on)
        {
            _hideIps = on;
            ShowHideButton();
            _runShown = null;
        }

        /// <summary>Text as shown: with the IPs masked while 「隐藏 IP」 is on (for screenshots).</summary>
        string M(string s) { return _hideIps ? Redactor.MaskIps(s) : s; }

        // ------------------------------------------------------------ state

        public void Render(LocalState l, ExitState x, Verdict v, bool busy, bool restricted, string exitNotice = null)
        {
            _l = l; _x = x; _v = v; _busy = busy; _restricted = restricted; _exitNotice = exitNotice;
            Draw();
        }

        void Draw()
        {
            LocalState l = _l;
            ExitState x = _x;
            Verdict v = _v;
            bool busy = _busy;
            _scroll.SuspendLayout();
            _banner.Visible = _restricted;
            bool notice = !string.IsNullOrEmpty(_exitNotice); // (Visible reads false until the window is shown)
            _notice.Visible = notice;
            if (notice) _noticeText.Set(Mark.Warn, M(_exitNotice));

            _refresh.Enabled = !busy;
            _checked.Text = busy ? "正在检查…" : x != null ? "上次检查 " + x.Time.ToString("HH:mm:ss") : "";
            DrawHero(v);

            // the three sites' scores
            DrawSuper(x);
            DrawPure(x, busy);
            DrawTrust(x, busy);

            // what each site sees
            SetOverseasRow(x, busy);
            SetClaudeRow(x, busy);
            SetTypeRow(x, busy);
            SetExit(_rDomestic, x == null ? null : x.Domestic, busy, false);

            DrawProtection(l);
            ShowWizardNav();
            _history.Refresh24();

            // runtime
            if (l != null)
            {
                _states[0].Set(l.TunUp ? Mark.Ok : Mark.Fail, l.TunUp ? "已连接（Meta）" : "未连接");
                _states[1].Set(!l.ServiceInstalled ? Mark.Fail : l.ServiceRunning ? Mark.Ok : Mark.Fail,
                    !l.ServiceInstalled ? "未安装" : l.ServiceRunning ? "运行中" : "已停止");
                Mark wm;
                string wt = Watchdog(l, out wm);
                _states[2].Set(wm, wt);
            }
            SetDnsRow(x, busy);
            SetWebRtcRow(x, l, busy);
            DrawAcceptance();
            _scroll.ResumeLayout(true);
            Balance();
            Arrange();
        }

        void DrawHero(Verdict v)
        {
            Color soft, edge;
            switch (v.Severity)
            {
                case Severity.Good: case Severity.Info: soft = Theme.GoodSoft2; edge = Theme.Mix(Theme.GoodSoft2, Theme.Good, 0.25f); break;
                case Severity.Warn: soft = Theme.WarnSoft2; edge = Theme.Mix(Theme.WarnSoft2, Theme.Warn, 0.3f); break;
                case Severity.Bad: soft = Theme.BadSoft2; edge = Theme.Mix(Theme.BadSoft2, Theme.Bad, 0.3f); break;
                default: soft = Theme.Hover; edge = Theme.Border; break;
            }
            _hero.Tint = soft;
            _hero.BorderColor = edge;
            Image old = _icon.Image;
            _icon.Image = TrayApp.BitmapFor(v, Ui.Px(52));
            if (old != null) old.Dispose();
            _headline.Text = v.Headline;
            Color hc = TrayApp.ColorFor(v);
            // the tray's state colors, as text on the dark card
            _headline.ForeColor = hc == Icons.Green ? Theme.GoodText : hc == Icons.Amber ? Theme.WarnText : hc == Icons.Red ? Theme.BadText :
                                  hc == Icons.Brand ? Theme.Info : Theme.Text;
            _advice.Text = M(v.Advice);
            DrawRoute(_l, _x);
            LayoutHero();
            _hero.Invalidate(true);
        }

        void LayoutHero()
        {
            int w = _hero.Width, p = Ui.Px(24);
            _icon.Location = new Point(p, p);
            int tx = _icon.Right + Ui.Px(14);
            bool side = w >= Ui.Px(640); // buttons on the right; below the text when narrow
            int bw = _hide.Width + Ui.Px(4) + _refresh.Width;
            int tw = side ? w - tx - bw - p - Ui.Px(12) : w - tx - p;
            _headline.MaximumSize = new Size(tw, 0);
            _advice.MaximumSize = new Size(tw, 0);
            _headline.Location = new Point(tx, p - Ui.Px(5));
            _icon.Top = _headline.Top + Math.Max(0, (_headline.Height - _icon.Height) / 2);
            _advice.Location = new Point(tx, _headline.Bottom + Ui.Px(4));
            int bottom = Math.Max(_icon.Bottom, _advice.Bottom);
            if (side)
            {
                // the buttons top right, when it was checked under them (lined up with the text in the button)
                _refresh.Location = new Point(w - p + Ui.Px(8) - _refresh.Width, p - Ui.Px(6));
                _hide.Location = new Point(_refresh.Left - Ui.Px(4) - _hide.Width, _refresh.Top);
                _checked.Location = new Point(_refresh.Right - Ui.Px(14) - _checked.PreferredWidth, _refresh.Bottom + Ui.Px(2));
                bottom = Math.Max(bottom, _checked.Bottom);
            }
            else
            {
                _hide.Location = new Point(tx - Ui.Px(14), bottom + Ui.Px(8));
                _refresh.Location = new Point(_hide.Right + Ui.Px(4), _hide.Top);
                _checked.Location = new Point(_refresh.Right + Ui.Px(6), _refresh.Top + (_refresh.Height - _checked.PreferredHeight) / 2);
                bottom = _refresh.Bottom - Ui.Px(6);
            }
            // the route map under it all, across the card
            _route.Width = w - p * 2;
            _route.Location = new Point(p, bottom + Ui.Px(22));
            _hero.Height = _route.Bottom + p - Ui.Px(6);
        }

        /// <summary>
        /// The route map in the banner, from what was measured: this PC (the domestic IP), the TUN
        /// adapter, the proxy exit (the overseas IP, residential or data center), and what
        /// overseas sites see. Where traffic gets through, dots run along the line.
        /// </summary>
        void DrawRoute(LocalState l, ExitState x)
        {
            bool deployed = l != null && l.Deployed;
            bool tun = l != null && l.TunUp;
            bool guard = deployed && !l.OffFlag && l.KillSwitchOn;
            ExitInfo dom = x == null ? null : x.Domestic, ovs = x == null ? null : x.Overseas;
            bool leak = x != null && Probe.IsLeak(x);
            bool exitOk = ovs != null && ovs.Ok && !leak;

            var pc = new RouteMap.Stop { Glyph = Theme.GlyphPc, Title = "这台电脑" };
            if (dom != null && dom.Ok) { pc.Mark = Mark.Ok; pc.Line1 = M(dom.Ip); pc.Line2 = dom.Where; }
            else { pc.Line1 = dom == null ? "检查中…" : "国内网站打不开"; pc.Line2 = "国内 IP"; }

            var nic = new RouteMap.Stop { Glyph = Theme.GlyphLock, Title = "虚拟网卡 TUN" };
            if (l == null) nic.Line1 = "检查中…";
            else if (tun) { nic.Mark = Mark.Ok; nic.Line1 = "已连接"; nic.Line2 = l.ServiceRunning ? "Clash Verge 服务运行中" : "Clash Verge 服务没在运行"; }
            else { nic.Mark = deployed ? Mark.Fail : Mark.Wait; nic.Line1 = "未连接"; nic.Line2 = deployed ? "Clash Verge 里打开虚拟网卡模式" : "还没部署"; }

            var exit = new RouteMap.Stop { Glyph = Theme.GlyphPin2, Title = "代理出口" };
            string kind = ExitKind(x);
            if (exitOk)
            {
                exit.Mark = kind == "机房" ? Mark.Warn : Mark.Ok;
                exit.Line1 = M(ovs.Ip);
                exit.Line2 = ovs.Country + (ovs.Country.Length > 0 && kind.Length > 0 ? " · " : "") + kind;
            }
            else if (leak) { exit.Mark = Mark.Fail; exit.Line1 = "被绕过了"; }
            else if (ovs != null) { exit.Mark = tun ? Mark.Fail : Mark.Wait; exit.Line1 = "连不上"; exit.Line2 = ovs.Error; }
            else exit.Line1 = "检查中…";

            var site = new RouteMap.Stop { Glyph = Theme.GlyphGlobe, Title = "海外网站" };
            if (leak) { site.Mark = Mark.Fail; site.Line1 = "看到的是国内 IP"; }
            else if (exitOk)
            {
                StunReply udp = x.Udp == null ? null : Probe.UdpLeak(x);
                site.Mark = udp != null ? Mark.Fail : Mark.Ok;
                site.Line1 = "只看到出口 IP";
                site.Line2 = x.Udp == null ? "" : udp != null ? "WebRTC 漏了真实 IP" : "WebRTC、QUIC 不漏";
            }
            else { site.Line1 = ovs == null ? "检查中…" : "打不开"; site.Line2 = ovs != null && guard ? "真实 IP 也出不去" : ""; }

            var links = new RouteMap.Link[3];
            var marks = new Mark[3];
            var notes = new string[3];
            if (tun) links[0] = RouteMap.Link.Flow;
            else if (guard) { links[0] = RouteMap.Link.Cut; marks[0] = Mark.Warn; notes[0] = "已断网，不漏 IP"; }
            else if (deployed) { links[0] = RouteMap.Link.Cut; marks[0] = Mark.Fail; notes[0] = "没接上"; }
            if (tun && exitOk) links[1] = RouteMap.Link.Flow;
            else if (tun && ovs != null && !ovs.Ok) { links[1] = RouteMap.Link.Cut; marks[1] = guard ? Mark.Warn : Mark.Fail; notes[1] = "出口连不上"; }
            if (exitOk) links[2] = RouteMap.Link.Flow;
            _route.Set(new[] { pc, nic, exit, site }, links, marks, notes, leak ? "绕过了代理：海外网站看到的是国内 IP" : null);
            RouteInfo nodes = x == null ? null : x.Route;
            _route.SetHops(nodes == null ? null : nodes.Jump, nodes == null ? null : nodes.JumpType, nodes == null ? null : nodes.Residential);
        }

        /// <summary>住宅, 移动网络, 机房, or "" for the overseas exit (IPPure and ip-api.com, as in the 类型 row).</summary>
        static string ExitKind(ExitState x)
        {
            IpPure p = Probe.CurrentPure(x);
            IpType t = Probe.CurrentType(x);
            bool pureOk = p != null && p.Ok && p.Ip == p.ForIp, apiOk = t != null && t.Ok;
            if (!pureOk && !apiOk) return "";
            bool? pureRes = pureOk ? p.Residential : (bool?)null;
            bool? apiRes = apiOk ? !t.Hosting : (bool?)null;
            if (pureRes != false && apiRes != false) return apiOk && t.Mobile ? "移动网络" : "住宅";
            if (pureRes != true && apiRes != true) return "机房";
            return "住宅或机房";
        }

        void DrawProtection(LocalState l)
        {
            bool deployed = l != null && l.Deployed;
            bool on = deployed && !l.OffFlag && l.KillSwitchOn;
            _protText.Text = l == null ? "正在检查…" :
                !l.Deployed ? "还没部署。部署后，代理一断开就自动断网，不会漏出真实 IP。" :
                l.OffFlag ? "已关闭：代理断开时，程序会直接用真实 IP 上网。\n打开开关重新保护。" :
                l.KillSwitchOn ? "已开启：代理断开时自动断网。\n" + l.KillSwitchDetail :
                l.KillSwitchReadError != null ? "读不到断网保护规则的状态（" + l.KillSwitchReadError + "）。" :
                "异常：" + l.KillSwitchDetail + "。\n打开开关重新开启保护。";
            _protText.ForeColor = l != null && l.Deployed && !l.OffFlag && l.KillSwitchMissing ? Theme.BadText : Theme.Muted;
            // (Visible reads false until the window is shown, so decide from the state.)
            bool showDeploy = l != null && !deployed;
            _toggle.Visible = !showDeploy;
            _toggle.Checked = on;
            _toggle.Enabled = l != null && (on ? l.Deployed : Paths.ScriptsDir != null);
            _deploy.Visible = showDeploy;
            _deploy.Enabled = Paths.ScriptsDir != null;
            Control right = showDeploy ? (Control)_deploy : _toggle;
            _protText.MaximumSize = new Size(Math.Max(Ui.Px(120), _protRow.Width - right.Width - Ui.Px(20)), 0);
            _protText.Location = new Point(0, _protTitle.Bottom + Ui.Px(4));
            int h = Math.Max(_protText.Bottom, right.Height);
            right.Location = new Point(_protRow.Width - right.Width, Math.Max(0, (h - right.Height) / 2));
            _protRow.Height = h + Ui.Px(2);
        }

        // ------------------------------------------------------------ the figures

        static Color ScoreColor(int score) { return score < 30 ? Theme.Good : score < IpPure.RiskyScore ? Theme.Warn : Theme.Bad; }

        static Color TrustColor(int score) { return score >= 50 ? Theme.Good : score >= 25 ? Theme.Warn : Theme.Bad; }

        /// <summary>Why there is nothing to show yet, for a figure that needs the overseas exit.</summary>
        static string Pending(ExitState x, bool busy)
        {
            if (x == null || x.Overseas == null) return busy ? "检查中…" : "等待检查";
            if (!x.Overseas.Ok) return "海外出口连不上";
            if (Probe.IsLeak(x)) return "出口泄漏时不查";
            return busy ? "检查中…" : "还没查到";
        }

        static string When(DateTime t)
        {
            TimeSpan ago = DateTime.Now - t;
            return ago.TotalMinutes < 1 ? "刚刚" : t.Date == DateTime.Today ? "今天 " + t.ToString("HH:mm") : t.ToString("MM-dd HH:mm");
        }

        /// <summary>IPSuper's score, as its page showed it last for the exit in use now.</summary>
        void DrawSuper(ExitState x)
        {
            IpSuperResult r = IpSuperResult.Last;
            bool current = r != null && x != null && x.Overseas != null && x.Overseas.Ok && r.Ip == x.Overseas.Ip;
            if (!current)
            {
                _kSuper.Set("去查询", Theme.Accent, r == null ? "点开就查当前出口" : "出口换过了，点开重新查");
                return;
            }
            var parts = new List<string>();
            if (r.Badge.Length > 0) parts.Add(r.Badge);
            if (r.Threats.Length > 0) parts.Add("威胁 " + r.Threats);
            parts.Add(When(r.Time) + " 查的");
            _kSuper.Set(r.Score, r.Color, string.Join(" · ", parts), "/ 100", r.ScoreValue);
        }

        void DrawPure(ExitState x, bool busy)
        {
            IpPure p = Probe.CurrentPure(x);
            if (p == null) { _kPure.Set("—", Theme.Faint, Pending(x, busy)); return; }
            if (!p.Ok) { _kPure.Set("—", Theme.Faint, "IPPure 查不到（" + p.Error + "）"); return; }
            if (p.Score < 0) { _kPure.Set("—", Theme.Faint, "IPPure 不给这个 IP 打分（IPv6）"); return; }
            _kPure.Set(p.Score.ToString(), ScoreColor(p.Score),
                "风险系数 · " + p.ScoreWord + (p.Ip != p.ForIp ? " · 它看到的 IP 不同" : ""), "/ 100", p.Score);
        }

        void DrawTrust(ExitState x, bool busy)
        {
            IpTrust t = Probe.CurrentTrust(x);
            if (t == null) { _kTrust.Set("—", Theme.Faint, Pending(x, busy)); return; }
            if (!t.Ok) { _kTrust.Set("—", Theme.Faint, "查不到（" + t.Error + "）"); return; }
            if (t.Score < 0) { _kTrust.Set("—", Theme.Faint, "ip.net.coffee 没给这个 IP 评分"); return; }
            List<string> flags = t.Flags;
            _kTrust.Set(t.Score.ToString(), TrustColor(t.Score),
                t.ScoreWord + " · " + (flags.Count > 0 ? "标记为 " + string.Join("、", flags) : "没有 VPN、代理、滥用记录"), "/ 100", t.Score);
        }

        // ------------------------------------------------------------ the rows

        void SetExit(SourceRow row, ExitInfo e, bool busy, bool leak)
        {
            if (e == null) { row.Set(Mark.Wait, busy ? "检查中…" : "—"); return; }
            if (!e.Ok) { row.Set(Mark.Fail, "连不上（" + e.Error + "）"); return; }
            row.Set(leak ? Mark.Fail : Mark.Ok, M(e.Ip) + (string.IsNullOrEmpty(e.Where) ? "" : " · " + e.Where));
        }

        /// <summary>The overseas exit, with where it is and whose network (IPPure, else ip-api.com) under it.</summary>
        void SetOverseasRow(ExitState x, bool busy)
        {
            ExitInfo e = x == null ? null : x.Overseas;
            bool leak = x != null && Probe.IsLeak(x);
            SetExit(_rOverseas, e, busy, leak);
            if (e == null || !e.Ok || leak) return;
            var where = new List<string>();
            IpPure p = Probe.CurrentPure(x);
            IpType t = Probe.CurrentType(x);
            if (p != null && p.Ok && p.Ip == p.ForIp)
            {
                string place = p.Place;
                if (place.Length > 0) where.Add(place);
                if (p.Asn > 0) where.Add("AS" + p.Asn + (p.AsOrg.Length > 0 ? " " + p.AsOrg : ""));
            }
            else if (t != null && t.Ok)
            {
                string who = t.As.Length > 0 ? t.As : t.Isp;
                if (who.Length > 0) where.Add(who);
            }
            if (where.Count > 0)
                _rOverseas.Set(Mark.Ok, M(e.Ip) + (string.IsNullOrEmpty(e.Where) ? "" : " · " + e.Where) + "\n" + string.Join(" · ", where));
        }

        /// <summary>What claude.ai's own edge saw: through the Claude rules, not the catch-all.</summary>
        void SetClaudeRow(ExitState x, bool busy)
        {
            ExitInfo c = x == null ? null : x.Claude;
            if (c == null) { _rClaude.Set(Mark.Wait, busy ? "检查中…" : "每 5 分钟查一次"); return; }
            if (!c.Ok) { _rClaude.Set(Mark.Warn, "查不到（" + c.Error + "）"); return; }
            bool leak = Probe.ClaudeLeak(x);
            bool region = c.Country == "HK" || c.Country == "MO";
            bool differs = !leak && x.Overseas != null && x.Overseas.Ok && x.Overseas.Ip != c.Ip;
            string note = leak ? "（不是住宅出口！）" : region ? "（Claude 不支持这个地区）" : differs ? "（和海外网站看到的不同）" : "";
            _rClaude.Set(leak ? Mark.Fail : region || differs ? Mark.Warn : Mark.Ok,
                M(c.Ip) + (c.Country.Length > 0 ? " · " + c.Country : "") + note);
        }

        /// <summary>Residential or data center by IPPure and ip-api.com together, and native or announced.</summary>
        void SetTypeRow(ExitState x, bool busy)
        {
            IpPure p = Probe.CurrentPure(x);
            IpType t = Probe.CurrentType(x);
            bool pureOk = p != null && p.Ok && p.Ip == p.ForIp, apiOk = t != null && t.Ok;
            if (!pureOk && !apiOk)
            {
                _rType.Set(Mark.Wait, t != null && !t.Ok ? "查不到（" + t.Error + "）" : Pending(x, busy));
                return;
            }
            bool? pureRes = pureOk ? p.Residential : (bool?)null;
            bool? apiRes = apiOk ? !t.Hosting : (bool?)null;
            string what, why;
            Mark mark;
            string by = pureOk && apiOk ? "IPPure、ip-api 一致" : pureOk ? "据 IPPure" : "据 ip-api";
            if (pureRes != false && apiRes != false) { what = apiOk && t.Mobile ? "移动网络" : "住宅"; mark = Mark.Ok; why = by; }
            else if (pureRes != true && apiRes != true) { what = "机房 IP（数据中心）"; mark = Mark.Warn; why = by; }
            else
            {
                what = "说法不一";
                mark = Mark.Warn;
                why = "IPPure 说" + (pureRes == true ? "住宅" : "机房") + "，ip-api 说" + (apiRes == true ? "住宅" : "机房");
            }
            if (pureOk) what += " · " + (p.Broadcast ? "广播 IP" : "原生 IP");
            if (apiOk && t.Proxy) { why += " · 被标记为代理"; mark = Mark.Warn; }
            _rType.Set(mark, what + "\n" + why);
        }

        /// <summary>
        /// The DNS leak test: which DNS servers looked up names visited through the proxy (none
        /// may be in China), and whether this PC's resolver is answered by Clash (fake-ip).
        /// </summary>
        void SetDnsRow(ExitState x, bool busy)
        {
            DnsState d = Probe.CurrentDns(x);
            if (d == null) { _dnsLine.Set(Mark.Wait, Pending(x, busy)); return; }
            string local = d.FakeIp == true ? "本机 DNS 由 Clash 接管（fake-ip）" :
                           d.FakeIp == false ? "本机 DNS 没经过 Clash（解析出 " + M(d.FakeIpAnswer) + "）" :
                           "本机 DNS 没有应答（" + d.FakeIpAnswer + "）";
            if (!d.Ok)
            {
                _dnsLine.Set(d.FakeIp == true ? Mark.Ok : Mark.Warn, (d.FakeIp == true ? "不经运营商 DNS" : "无法确认") + "\n" + local + "\n泄漏测试没做成（" + d.Error + "），稍后再试");
                return;
            }
            // one line per country and network, the domestic ones first
            string[] seen = d.Servers.GroupBy(v => v.Country + "|" + v.Org).OrderBy(g => g.First().Country == "CN" ? 0 : 1).Select(g =>
            {
                DnsServer v = g.First();
                return (v.Country.Length > 0 ? v.Country : "?") + (v.Org.Length > 0 ? " · " + v.Org : "") + (g.Count() > 1 ? "（" + g.Count() + " 个）" : "");
            }).ToArray();
            string who = seen.Length > 1 ? "\n" + string.Join("\n", seen) : string.Join("", seen);
            if (d.Leak) { _dnsLine.Set(Mark.Fail, "泄漏：国内 DNS 服务器参与了解析\n解析服务器：" + who); return; }
            if (d.Servers.Count == 0) { _dnsLine.Set(Mark.Warn, "无法确认：测试没看到任何 DNS 服务器\n" + local); return; }
            string cc = x.Overseas.Country;
            bool elsewhere = cc.Length > 0 && d.Servers.Any(v => v.Country.Length > 0 && v.Country != cc);
            _dnsLine.Set(d.FakeIp != true || elsewhere ? Mark.Warn : Mark.Ok,
                (elsewhere ? "不泄漏，但 DNS 服务器和出口不在同一个国家" : "不泄漏：网站域名在出口一侧解析") +
                "\n解析服务器：" + who + "\n" + local);
        }

        /// <summary>
        /// WebRTC: what overseas STUN servers saw (WebRTC and QUIC go this way): nothing (refused,
        /// the residential is TCP only), the residential exit, or the real IP; and Chrome's policy.
        /// </summary>
        void SetWebRtcRow(ExitState x, LocalState l, bool busy)
        {
            bool policyOk = l == null || l.ChromeWebRtc == "disable_non_proxied_udp";
            string policy = l == null ? "" :
                            policyOk ? "Chrome 策略：WebRTC 只走代理" :
                            l.ChromeWebRtc == null ? "Chrome 的 WebRTC 策略没设置" + (l.Deployed ? "（重新部署会设上）" : "（部署时会设）") :
                            "Chrome 的 WebRTC 策略是 " + l.ChromeWebRtc + "，应为 disable_non_proxied_udp";
            string tail = policy.Length > 0 ? "\n" + policy : "";
            bool warnPolicy = !policyOk && l.Deployed;
            if (x == null || x.Udp == null) { _rtcLine.Set(Mark.Wait, (busy ? "检查中…" : "每 5 分钟查一次") + tail); return; }
            StunReply leak = Probe.UdpLeak(x);
            if (leak != null)
            {
                int i = leak.Server.LastIndexOf(':');
                _rtcLine.Set(Mark.Fail, "泄漏：" + (i > 0 ? leak.Server.Substring(0, i) : leak.Server) + " 看到 " + M(leak.Mapped) + tail);
                return;
            }
            StunReply via = Array.Find(x.Udp.Overseas, o => o.Ok);
            if (via != null)
                _rtcLine.Set(warnPolicy ? Mark.Warn : Mark.Ok, "不泄漏：海外 UDP 走住宅出口\n海外 STUN 看到的是住宅出口（" + M(via.Mapped) + "）" + tail);
            else if (Array.Exists(x.Udp.Domestic, d => d.Ok))
                _rtcLine.Set(warnPolicy ? Mark.Warn : Mark.Ok, "不泄漏：海外 UDP 已拦截\n海外 STUN 没有响应，浏览器会改走 TCP" + tail);
            else _rtcLine.Set(Mark.Warn, "无法确认：国内的 STUN 也没响应" + tail);
        }

        static StatusLine Line(int width, Mark mark, string text)
        {
            var l = new StatusLine(width) { AutoHide = false, QuietTail = true, Margin = Ui.Pad(0, 2, 0, 4) };
            l.Set(mark, text);
            return l;
        }

        static string Watchdog(LocalState l, out Mark mark)
        {
            mark = Mark.Ok;
            if (!l.Deployed) { mark = Mark.Wait; return "—"; }
            if (l.OffFlag) { mark = Mark.Wait; return "已暂停（保护关闭）"; }
            if (!l.WatchdogLast.HasValue) { mark = Mark.Warn; return "没有运行记录"; }
            TimeSpan ago = DateTime.Now - l.WatchdogLast.Value;
            string when = ago.TotalSeconds < 90 ? (int)Math.Max(0, ago.TotalSeconds) + " 秒前" :
                          ago.TotalMinutes < 120 ? (int)ago.TotalMinutes + " 分钟前" :
                          l.WatchdogLast.Value.ToString("MM-dd HH:mm");
            if (l.WatchdogFailed) { mark = Mark.Fail; return "上次报错（" + when + "）"; }
            if (Probe.WatchdogStale(l)) { mark = Mark.Warn; return "超过 " + Probe.WatchdogStaleMinutes + " 分钟没运行（" + when + "）"; }
            return "正常（" + when + "）";
        }
    }

    /// <summary>
    /// What the IPSuper page showed last (score, its own word for it, threats, the IP it
    /// looked at), kept in the data folder so the overview still has it after a restart.
    /// </summary>
    sealed class IpSuperResult
    {
        public string Ip = "", Score = "", Badge = "", Threats = "";
        public DateTime Time;

        /// <summary>For previews: where to write instead of the data folder.</summary>
        public static string PreviewOut;

        static string FilePath { get { return PreviewOut ?? Path.Combine(Paths.DataDir, "ipsuper.txt"); } }
        static IpSuperResult _last;
        static bool _loaded;

        /// <summary>The newest result (read from disk the first time).</summary>
        public static IpSuperResult Last
        {
            get
            {
                if (!_loaded)
                {
                    _loaded = true;
                    if (PreviewOut != null) return null;
                    try
                    {
                        string[] p = File.Exists(FilePath) ? File.ReadAllLines(FilePath) : new string[0];
                        long ticks;
                        if (p.Length >= 5 && long.TryParse(p[0], out ticks))
                            _last = new IpSuperResult { Time = new DateTime(ticks), Ip = p[1], Score = p[2], Badge = p[3], Threats = p[4] };
                    }
                    catch (Exception e) { App.Log("ipsuper.txt: " + e.Message); }
                }
                return _last;
            }
            set { _loaded = true; _last = value; }
        }

        public void Save()
        {
            try { File.WriteAllLines(FilePath, new[] { Time.Ticks.ToString(), Ip, Score, Badge, Threats }); }
            catch (Exception e) { App.Log("ipsuper.txt: " + e.Message); }
        }

        public int ScoreValue
        {
            get
            {
                var m = System.Text.RegularExpressions.Regex.Match(Score ?? "", @"\d+");
                int n;
                return m.Success && int.TryParse(m.Value, out n) ? Math.Max(0, Math.Min(100, n)) : -1;
            }
        }

        /// <summary>
        /// IPSuper's 综合安全分 is larger-is-better: 安全 from 80, 普通 from 50, 危险 below (its
        /// own words, used when shown; the score otherwise).
        /// </summary>
        public Mark Mark
        {
            get
            {
                string b = Badge ?? "";
                if (b.Contains("危") || b.Contains("风险")) return Mark.Fail;
                if (b.Contains("普通") || b.Contains("一般")) return Mark.Warn;
                if (b.Contains("安全")) return Mark.Ok;
                int s = ScoreValue;
                return s < 0 ? Mark.None : s >= 80 ? Mark.Ok : s >= 50 ? Mark.Warn : Mark.Fail;
            }
        }

        public Color Color
        {
            get { Mark m = Mark; return m == Mark.Ok ? Theme.Good : m == Mark.Warn ? Theme.Warn : m == Mark.Fail ? Theme.Bad : Theme.Faint; }
        }
    }
}
