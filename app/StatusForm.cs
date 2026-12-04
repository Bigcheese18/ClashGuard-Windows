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
        SideStatus _sideStatus;           // above 遇到问题: the state and the overseas exit, on every page
        Release _previewUpdate; // preview only: as if a check had found one
        NavItem _navHome, _navAccept, _navRecords, _navTask, _navWizard, _navNodes, _navVerge, _navHelp, _navSettings;
        readonly List<NavItem> _navSites = new List<NavItem>();
        readonly Dictionary<NavItem, string> _navTips = new Dictionary<NavItem, string>();
        bool _collapsed, _sideDone;
        bool _taskOn, _wizardOn;          // whether 执行中 / 部署向导 are in the side bar (Visible reads false until shown)

        // the pages other than the overview (made when first opened)
        Control _current;
        readonly Dictionary<string, WebPage> _webPages = new Dictionary<string, WebPage>();
        FormHost _nodesHost, _wizardHost, _runnerHost;
        Control _runnerBack;              // what was shown when the run started; shown again when it closes
        CardPage _nodesError, _helpPage, _settingsPage, _acceptPage, _recordsPage;
        // 记录: the 30 days (picking a day shows its events under them)
        HistoryView _recHistory;
        Section _recEventsCard;
        FlowLayoutPanel _recEvents;
        DateTime _recDay = DateTime.Today;
        string _recShown;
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
        Section _exitCard, _protCard;     // side by side when wide: the two columns end on one line
        Section _directCard;              // 直连程序: under 各网站看到的出口
        FlowLayoutPanel _directList;
        FlatButton _directAdd;
        string _directShown;              // what _directList shows (rebuilt when it changes)
        bool _sideBySide;
        Panel _protRow;
        Label _protTitle, _protText;
        ToggleSwitch _toggle;
        FlatButton _deploy;
        FlatButton _pause;            // 暂停… (menu of durations) while on; 立即恢复 while paused
        ContextMenuStrip _pauseMenu;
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

        static readonly string[] StateRows = { L.T("虚拟网卡（TUN）", "Virtual adapter (TUN)"), L.T("Clash Verge 服务", "Clash Verge service"), L.T("自愈任务", "Watchdog") };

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
            Blurb = L.T("打开就查当前海外出口，结果记到概览。汇总 IPQualityScore、Scamalytics、AbuseIPDB、IP2Location 等多个库", "Opens on the current overseas exit, and the result goes to the overview. Combines IPQualityScore, Scamalytics, AbuseIPDB, IP2Location and more"),
            Probe = IpSuperProbe,
        };

        static readonly WebSite SitePure = new WebSite
        {
            Key = "ippure", Name = "IPPure", Host = "ippure.com", Url = "https://ippure.com/", Glyph = Theme.GlyphDiagnostic, Tint = Theme.Good,
            Blurb = L.T("IPPure 风险系数（越小越干净）、住宅还是机房、原生还是广播 IP", "IPPure risk score (lower is cleaner), residential or datacenter, native or broadcast IP"),
            Zoom = 0.7, // its ad columns cover the report below about 1400 px
        };

        static readonly WebSite SiteCoffee = new WebSite
        {
            Key = "netcoffee", Name = "ip.net.coffee", Host = "ip.net.coffee", Url = "https://ip.net.coffee/claude/", Glyph = Theme.GlyphGlobe,
            Tint = Color.FromArgb(217, 119, 87),
            Blurb = L.T("Claude 信任评分、VPN / 代理 / 滥用检测、DNS 和 WebRTC 泄漏", "Claude trust score, VPN / proxy / abuse checks, DNS and WebRTC leaks"),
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
            _ver = new Label { Text = L.T("版本 ", "Version ") + App.Version, AutoSize = true, Font = Theme.Small, ForeColor = Theme.Faint, BackColor = Color.Transparent };
            _side.Controls.Add(_logo);
            _side.Controls.Add(_brand);
            _side.Controls.Add(_ver);

            _navHome = Nav(Theme.GlyphDashboard, L.T("概览", "Overview"), L.T("保护状态、三个网站的评分、各网站看到的出口、断网保护、防泄漏和直连程序", "Protection state, the three sites' scores, the exit each site sees, protection, leak checks and direct programs"), ShowOverview);
            _navHome.Selected = true;
            _navAccept = Nav(Theme.GlyphTasks, L.T("验收", "Acceptance"), L.T("逐项检查保护是否到位：普通验收 1-9（不断网）和破坏性验收 1-3（会短暂断网），以及最近一次的结果", "Checks one by one that protection is in place: acceptance 1-9 (the network stays up) and disruptive acceptance 1-3 (the network drops briefly), with the latest results"), OpenAcceptancePage);
            _navRecords = Nav(Theme.GlyphHistory, L.T("记录", "Records"), L.T("最近 30 天的保护记录，以及每天发生过的事：断网、暂停、出口变化、验收和自愈任务的修复", "The last 30 days of protection, and what happened each day: cut-offs, pauses, exit changes, acceptance runs and the watchdog's repairs"), OpenRecords);
            // shown while a script run is open (运行验收, 关闭 / 开启保护, 恢复, 部署)
            _navTask = Nav(Theme.GlyphPlay, L.T("执行中", "Running"), L.T("正在执行或刚刚完成的操作", "The task running now or just finished"), () => { if (_runnerHost != null) Show(_runnerHost); });
            _navTask.Visible = false;
            // shown until deployed, and while the wizard is open (otherwise it is in 设置)
            _navWizard = Nav(Theme.GlyphRocket, L.T("部署向导", "Setup wizard"), L.T("首次使用：按步骤完成这台电脑的配置", "First use: set this PC up step by step"), OpenWizard);
            _navWizard.Visible = false;

            _sitesLabel = GroupLabel(L.T("IP 检测", "IP checks"));
            foreach (WebSite site in Sites)
            {
                WebSite s = site;
                NavItem n = Nav(s.Glyph, s.Name, s.Blurb, () => OpenSite(s.Key));
                n.Tint = s.Tint;
                n.Tag = s.Key;
                _navSites.Add(n);
            }

            _proxyLabel = GroupLabel(L.T("代理", "Proxy"));
            _navNodes = Nav(Theme.GlyphSwitch, L.T("管理节点", "Nodes"), L.T("更换住宅、添加跳板、切换连接方式、测速", "Change the residential, add jumps, switch the connection mode, test speed"), OpenNodes);
            _navVerge = Nav(Theme.GlyphOpen, "Clash Verge", L.T("打开 Clash Verge 的窗口：节点延迟、连接和日志", "Opens the Clash Verge window: node latency, connections and logs"), () => { if (_app != null) _app.OpenClashVerge(); });

            _navHelp = Nav(Theme.GlyphHelp, L.T("遇到问题", "Help"), L.T("无法上网时的处理步骤，以及导出诊断包", "What to do when you cannot get online, and exporting diagnostics"), OpenHelp);
            _navHelp.Tint = Theme.Warn;
            _navSettings = Nav(Theme.GlyphSettings, L.T("设置", "Settings"), L.T("开机自启、IP 变化提醒、检查更新、部署向导、恢复到部署前、关于、退出", "Start at login, IP change alerts, updates, setup wizard, restore, about, quit"), OpenSettings);
            // shown while a newer release is out
            _navUpdate = Nav(Theme.GlyphDownload, L.T("更新", "Update"), L.T("有新版本：从 GitHub 下载并替换，完成后自动重新启动", "A new version is out: download it from GitHub and replace this one, then restart"), () => { if (_app != null) _app.StartUpdate(this); });
            _navUpdate.Tint = Theme.Good;
            _navUpdate.Visible = false;

            _sideStatus = new SideStatus();
            _sideStatus.Click += (s, e) => ShowOverview();
            _side.Controls.Add(_sideStatus);
            _sideStatus.Set(Theme.Faint, L.T("正在检查…", "Checking…"), "");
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
            Place(_navRecords, x, ref y, w);
            if (_taskOn) Place(_navTask, x, ref y, w);
            Group(_sitesLabel, x, ref y);
            foreach (NavItem n in _navSites) Place(n, x, ref y, w);
            Group(_proxyLabel, x, ref y);
            Place(_navNodes, x, ref y, w);
            Place(_navVerge, x, ref y, w);
            // 遇到问题 and 设置 sit at the bottom (below the rest when the window is short)
            Release update = _app != null ? _app.UpdateAvailable : _previewUpdate;
            _navUpdate.Visible = update != null;
            if (update != null) _navUpdate.Text = L.T("更新到 ", "Update to ") + update.Tag;
            int bottom = Math.Max(y + Ui.Px(12), _side.Height - Ui.Px(14) - Ui.Px(40) * (update != null ? 3 : 2));
            // the status just above them, when the window is tall enough
            _sideStatus.Collapsed = _collapsed;
            int sh = _sideStatus.Want, st = bottom - sh - Ui.Px(10);
            bool room = st >= y + Ui.Px(12); // (Visible reads false until the window is shown)
            _sideStatus.Visible = room;
            if (room) _sideStatus.Bounds = new Rectangle(x, st, w, sh);
            if (update != null) Place(_navUpdate, x, ref bottom, w);
            Place(_navHelp, x, ref bottom, w);
            Place(_navSettings, x, ref bottom, w);
            foreach (KeyValuePair<NavItem, string> t in _navTips)
                _tips.SetToolTip(t.Key, _collapsed ? t.Key.Text + L.T("：", ": ") + t.Value : t.Value);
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
            if (page == _recordsPage) return _navRecords;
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
            string err = L.T("预览模式没有配置文件。", "Preview mode has no profile.");
            string path = _app != null ? ProfileEditor.CurrentProfilePath(out err) : null;
            if (path == null)
            {
                // the reason, in place of the page (Clash Verge missing, no profile yet...)
                if (_nodesError != null) { _pages.Controls.Remove(_nodesError); _nodesError.Dispose(); }
                string reason = err;
                _nodesError = new CardPage(L.T("管理节点", "Nodes"), null)
                {
                    Fill = (col, w) =>
                    {
                        var c = new Callout(w);
                        c.Set(Mark.Info, reason);
                        col.Controls.Add(c);
                        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = Padding.Empty };
                        var retry = new FlatButton(L.T("重试", "Retry"), ButtonKind.Primary, Theme.GlyphRefresh);
                        retry.Click += (s, e) => OpenNodes();
                        var verge = new FlatButton(L.T("打开 Clash Verge", "Open Clash Verge"), ButtonKind.Secondary, Theme.GlyphOpen);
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
            if (_runnerBack == _wizardHost && _wizardHost != null) r.CloseText = L.T("返回部署向导", "Back to the setup wizard");
            else if (_runnerBack != _scroll) r.CloseText = L.T("返回", "Back");
            _runnerHost = Host(r, () =>
            {
                _runnerHost = null;
                _taskOn = false;
                LayoutSide();
            });
            _navTask.Text = r.Action.Title;
            _navTips[_navTask] = r.Action.Title + L.T("：正在执行或刚执行完", ": running or just finished");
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
                _acceptPage = new CardPage(L.T("验收", "Acceptance"), L.T("逐项检查断网保护和防泄漏措施是否到位。结果和完整日志只保存在这台电脑上。", "Checks one by one that protection and the leak guards are in place. The results and full logs stay on this PC.")) { Fill = FillAcceptance };
            else _acceptPage.Rebuild();
            Show(_acceptPage);
        }

        /// <summary>A run of the given key is open and not finished.</summary>
        bool RunBusy(string key)
        {
            var r = _runnerHost != null && !_runnerHost.IsDisposed ? _runnerHost.Form as RunnerForm : null;
            return r != null && r.Action.Key == key && r.Busy;
        }

        static int[] QuietTests { get { return RunnerForm.QuietTests; } }
        static int[] DisruptiveTests { get { return RunnerForm.DisruptiveTests; } }

        void FillAcceptance(FlowLayoutPanel col, int w)
        {
            bool scripts = Paths.ScriptsDir != null;

            LastRun r = LastRun.Read();
            var right = new List<Control>();
            if (r != null)
            {
                string log = r.LogPath;
                right.Add(Btn(L.T("查看日志", "View log"), ButtonKind.Ghost, Theme.GlyphLog, () => Shell.Open(log)));
            }
            bool busy = RunBusy("acceptance");
            FlatButton run = Btn(busy ? L.T("查看进度", "View progress") : L.T("运行", "Run"), ButtonKind.Primary, Theme.GlyphTasks, OpenAcceptance);
            run.Enabled = scripts;
            right.Add(run);
            var quiet = new Section(w, L.T("普通验收 1-9", "Acceptance 1-9"), null, right.ToArray());
            int cw = quiet.ContentWidth;
            quiet.Add(Ui.Text(L.T("不会断网，约需 1 分钟，无需管理员权限。检查 Clash Verge 的设置和分流规则、国内与海外各自的出口、DNS、断网保护的过滤规则和自愈任务、海外 UDP（WebRTC、QUIC），以及浏览器的 WebRTC 设置。", "The network stays up; about a minute, no administrator rights needed. Checks Clash Verge's settings and routing rules, the domestic and overseas exits, DNS, the protection filters and watchdog, overseas UDP (WebRTC, QUIC) and the browsers' WebRTC settings."),
                cw, Theme.Muted, Ui.Pad(0, 0, 0, 10)));
            FillRun(quiet, cw, r, QuietTests, L.T("尚未运行。点击右上角的「运行」开始。", "Not run yet. Click Run at the top right to start."));
            col.Controls.Add(quiet);

            LastRun d = LastRun.ReadDisruptive();
            right.Clear();
            if (d != null)
            {
                string log = d.LogPath;
                right.Add(Btn(L.T("查看日志", "View log"), ButtonKind.Ghost, Theme.GlyphLog, () => Shell.Open(log)));
            }
            bool dBusy = RunBusy("disruptive");
            FlatButton dRun = Btn(dBusy ? L.T("查看进度", "View progress") : L.T("运行…", "Run…"), ButtonKind.Secondary, Theme.GlyphTasks, () =>
            {
                if (RunBusy("disruptive")) Show(_runnerHost);
                else if (_app != null) _app.RunDisruptive(this);
            });
            dRun.Enabled = scripts;
            right.Add(dRun);
            var hard = new Section(w, L.T("破坏性验收 1-3", "Disruptive acceptance 1-3"), null, right.ToArray()) { Margin = Padding.Empty };
            hard.Add(Ui.Text(L.T("主动制造故障：出口失效、代理服务停止、Clash Verge 界面退出，检查程序是否会绕过代理、使用真实 IP 联网。约需 2-5 分钟，期间会短暂断网，每项结束后自动恢复；需要管理员确认。", "Causes faults on purpose (a dead exit, a stopped proxy service, a closed Clash Verge window) and checks that no program goes around the proxy with the real IP. About 2-5 minutes; the network drops for short spells and comes back after each; needs administrator approval."),
                cw, Theme.Muted, Ui.Pad(0, 0, 0, 10)));
            FillRun(hard, cw, d, DisruptiveTests, L.T("尚未运行。也可以在部署向导的最后一步运行。", "Not run yet. The setup wizard's last step can run it too."));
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
                string[] skipped = tests.Where(t => t.State == "SKIP").Select(t => RunnerForm.TestLabel(t.Number).ToString()).ToArray();
                string when = When(r.Time);
                if (r.Running) s.Add(Line(w, Mark.Wait, L.T("正在运行…（" + when + " 开始）", "Running… (since " + when + ")")));
                else
                    s.Add(Line(w, fail > 0 ? Mark.Fail : r.Finished ? Mark.Ok : Mark.Warn,
                        when + " · " + L.T((fail > 0 ? "失败 " + fail + " 项，通过 " + pass + " 项" : "通过 " + pass + " 项") +
                                           (skipped.Length > 0 ? "，跳过第 " + string.Join("、", skipped) + " 项" : "") + (r.Finished ? "" : "（未运行完）"),
                                           (fail > 0 ? fail + " failed, " + pass + " passed" : pass + " passed") +
                                           (skipped.Length > 0 ? ", skipped " + string.Join(", ", skipped) : "") + (r.Finished ? "" : " (did not finish)"))));
            }
            s.Add(Divider(w));
            foreach (int n in numbers)
            {
                TestResult t = tests.FirstOrDefault(v => v.Number == n);
                string name = RunnerForm.TestName(n);
                int label = RunnerForm.TestLabel(n);
                string text = label + ". " + (name.Length > 0 ? name : L.T("第 " + label + " 项", "Check " + label));
                Mark m;
                if (t == null) { m = Mark.None; if (r != null && !r.Running) text += L.T("\n本次没有结果", "\nNo result this time"); }
                else if (t.State == "PASS") m = Mark.Ok;
                else if (t.State == "FAIL") { m = Mark.Fail; if (t.Detail.Length > 0) text += "\n" + M(t.Detail); }
                else { m = Mark.Warn; text += L.T("\n跳过", "\nSkipped") + (t.Detail.Length > 0 ? L.T("：", ": ") + M(t.Detail) : ""); }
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

        // ------------------------------------------------------------ 记录

        public void OpenRecords() { OpenRecords(null); }

        /// <summary>记录, at <paramref name="day"/> when given (previews).</summary>
        public void OpenRecords(DateTime? day)
        {
            if (day.HasValue) _recDay = day.Value.Date;
            if (_recordsPage == null)
                _recordsPage = new CardPage(L.T("记录", "Records"), L.T("最近 30 天断网保护的状态，以及每天发生过的事。只保存在这台电脑上。", "Protection over the last 30 days, and what happened each day. Kept on this PC only.")) { Fill = FillRecords };
            else _recordsPage.Rebuild();
            Show(_recordsPage);
        }

        void FillRecords(FlowLayoutPanel col, int w)
        {
            // the 30 days, one at a time: when it was protected, cut off, leaking; how often the exit IP changed
            var hist = new Section(w, L.T("保护记录", "Protection record"), L.T("绿色为保护中，橙色为断网（保护生效，未泄漏 IP），红色为 IP 泄漏，灰色为 ClashGuard 未运行或电脑处于睡眠状态。点击日期查看当天的时间轴和事件，将鼠标移到色条上可查看具体时间。", "Green is protected, orange is cut off (protection worked, the IP did not leak), red is an IP leak, gray is ClashGuard not running or the PC asleep. Click a day for its timeline and events; hover over the bar for the times."));
            _recHistory = new HistoryView(hist.ContentWidth);
            _recHistory.Pick(_recDay);
            _recHistory.DayPicked += d => { _recDay = d; FillEvents(true); };
            hist.Add(_recHistory);
            col.Controls.Add(hist);

            // that day's events, newest first
            _recEventsCard = new Section(w, EventsTitle(_recDay));
            _recEvents = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
            _recEventsCard.Add(_recEvents);
            col.Controls.Add(_recEventsCard);
            _recShown = null;
            FillEvents(true);

            // the files they come from
            var raw = new Section(w, L.T("原始日志", "Raw logs"), L.T("排查问题时使用，内容主要是给协助排查的人看的。", "For troubleshooting; mostly for whoever helps you.")) { Margin = Padding.Empty };
            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, MaximumSize = new Size(raw.ContentWidth, 0), Margin = Padding.Empty };
            var files = new[]
            {
                Tuple.Create(L.T("ClashGuard 日志", "ClashGuard log"), App.LogPath, Theme.GlyphLog),
                Tuple.Create(L.T("自愈任务日志", "Watchdog log"), Records.WatchdogLog, Theme.GlyphLog),
                Tuple.Create(L.T("验收和操作记录", "Acceptance and task logs"), Paths.RunsDir, Theme.GlyphFolder),
                Tuple.Create(L.T("Clash Verge 日志", "Clash Verge logs"), Path.Combine(Paths.VergeDataDir, "logs"), Theme.GlyphFolder),
            };
            foreach (var f in files)
            {
                string path = f.Item2;
                FlatButton b = Btn(f.Item1, ButtonKind.Secondary, f.Item3, () => Shell.Open(path));
                b.Margin = Ui.Pad(0, 0, 8, 8);
                b.Enabled = _app != null && (File.Exists(path) || Directory.Exists(path));
                buttons.Controls.Add(b);
            }
            raw.Add(buttons);
            col.Controls.Add(raw);
        }

        static string EventsTitle(DateTime day)
        {
            if (day == DateTime.Today) return L.T("今天的事件", "Today's events");
            if (day == DateTime.Today.AddDays(-1)) return L.T("昨天的事件", "Yesterday's events");
            return L.English ? "Events on " + HistoryView.DayName(day) : HistoryView.DayName(day) + "的事件";
        }

        /// <summary>The picked day's events, again when they changed (or always, <paramref name="force"/>).</summary>
        void FillEvents(bool force)
        {
            if (_recEvents == null || _recEvents.IsDisposed) return;
            List<RecordEvent> events = Records.Day(_recDay);
            string key = _recDay.Ticks + "#" + _hideIps + "#" + string.Join("|", events.Select(e => e.Time.Ticks + "/" + e.Mark + "/" + e.Text + "/" + e.Detail));
            if (!force && key == _recShown) return;
            _recShown = key;
            _recEventsCard.Title = EventsTitle(_recDay);
            int w = _recEventsCard.ContentWidth;
            _recEvents.SuspendLayout();
            foreach (Control c in _recEvents.Controls.Cast<Control>().ToArray()) c.Dispose();
            _recEvents.Controls.Clear();
            if (events.Count == 0)
                _recEvents.Controls.Add(Line(w, Mark.None, _recDay == DateTime.Today ? L.T("今天还没有事件。", "Nothing yet today.") : L.T("这一天没有记录：ClashGuard 没有运行，或电脑处于关机、睡眠状态。", "No record that day: ClashGuard was not running, or the PC was off or asleep.")));
            const int most = 200;
            foreach (RecordEvent e in events.Take(most)) _recEvents.Controls.Add(EventRow(e, w));
            if (events.Count > most)
                _recEvents.Controls.Add(Line(w, Mark.None, L.T("还有 " + (events.Count - most) + " 条更早的事件没有显示，完整内容见下面的原始日志。", (events.Count - most) + " earlier events are not shown; the raw logs below have them all.")));
            _recEvents.ResumeLayout(true);
        }

        /// <summary>One event: its time, a mark and what happened (details in gray under it), and 日志 for a script run.</summary>
        Control EventRow(RecordEvent e, int w)
        {
            var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Ui.Pad(0, 3, 0, 7) };
            int tw = TextRenderer.MeasureText("00:00", Theme.Body).Width + Ui.Px(16);
            row.Controls.Add(new Label { Text = e.Time.ToString("HH:mm"), AutoSize = false, Width = tw, Height = Ui.Px(20), Font = Theme.Body, ForeColor = Theme.Muted, Margin = Padding.Empty, TextAlign = ContentAlignment.TopLeft });
            FlatButton log = null;
            if (e.LogPath != null)
            {
                string path = e.LogPath;
                log = Btn(L.T("日志", "Log"), ButtonKind.Ghost, Theme.GlyphLog, () => Shell.Open(path));
                // as tall as the text line, so the row does not grow
                log.AutoSize = false;
                log.Font = Theme.Small;
                log.Padding = Ui.Pad(8, 0, 8, 0);
                log.Size = new Size(log.GetPreferredSize(Size.Empty).Width, Ui.Px(22));
                log.Margin = Ui.Pad(8, 0, 0, 0);
                log.Enabled = _app != null;
            }
            var line = new StatusLine(w - tw - (log != null ? log.Width + Ui.Px(8) : 0)) { AutoHide = false, QuietTail = true, TailFont = Theme.Small, Indent = true, Margin = Padding.Empty };
            line.Set(e.Mark, M(e.Text) + (e.Detail.Length > 0 ? "\n" + M(e.Detail) : ""));
            row.Controls.Add(line);
            if (log != null) row.Controls.Add(log);
            return row;
        }

        /// <summary>记录 follows new states and runs while it is shown.</summary>
        void DrawRecords()
        {
            if (_recordsPage == null || _current != _recordsPage || _recHistory == null || _recHistory.IsDisposed) return;
            _recHistory.RefreshDays();
            FillEvents(false);
        }

        /// <summary>The side bar's status: the state in a few words, the overseas exit under it.</summary>
        void DrawSideStatus()
        {
            Verdict v = _v;
            LocalState l = _l;
            if (v == null) return;
            string title;
            switch (v.State)
            {
                case Overall.Protected: title = L.T("保护中", "Protected"); break;
                case Overall.Off:
                    title = l != null && l.Paused
                        ? (l.PauseUntil.Value > DateTime.Now ? L.T("已暂停，" + l.PauseUntil.Value.ToString("HH:mm") + " 恢复", "Paused until " + l.PauseUntil.Value.ToString("HH:mm")) : L.T("正在恢复保护…", "Resuming…"))
                        : L.T("断网保护已关闭", "Protection off");
                    break;
                case Overall.Leak: title = L.T("IP 泄漏", "IP leak"); break;
                case Overall.TunDown:
                case Overall.OverseasDown:
                case Overall.AllDown: title = L.T("已断网：代理不可用", "Cut off: proxy down"); break;
                case Overall.Abnormal: title = L.T("保护异常", "Protection fault"); break;
                case Overall.NotDeployed: title = L.T("尚未部署", "Not set up"); break;
                default: title = L.T("正在检查…", "Checking…"); break;
            }
            Color c = TrayApp.ColorFor(v);
            Color dot = c == Icons.Green ? Theme.Good : c == Icons.Amber ? Theme.Warn : c == Icons.Red ? Theme.Bad : c == Icons.Brand ? Theme.Info : Theme.Faint;
            ExitInfo o = _x != null ? _x.Overseas : null;
            string sub = "";
            if (v.State != Overall.NotDeployed && o != null)
                sub = o.Ok && o.Ip.Length > 0 ? (o.Country.Length > 0 ? o.Country + " · " : "") + M(o.Ip) : !o.Ok ? L.T("海外出口不通", "Overseas exit down") : "";
            int was = _sideStatus.Want;
            _sideStatus.Set(dot, title, sub);
            _tips.SetToolTip(_sideStatus, v.Headline + (sub.Length > 0 ? "\n" + L.T("海外出口：", "Overseas exit: ") + sub : "") + "\n" + L.T("点击打开概览", "Click for the overview"));
            if (_sideStatus.Want != was) LayoutSide();
        }

        // ------------------------------------------------------------ 遇到问题: 断网了怎么办, 导出诊断包

        public void OpenHelp()
        {
            if (_helpPage == null)
                _helpPage = new CardPage(L.T("遇到问题", "Help"), L.T("开启 ClashGuard 后完全无法上网时，请按顺序尝试 1-4；其他问题，请导出诊断包发给协助排查的人。", "If you cannot get online at all with ClashGuard on, try 1-4 in order. For anything else, export diagnostics and send them to whoever helps you.")) { Fill = FillHelp };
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
            var what = new Section(w, L.T("导出诊断包", "Export diagnostics")) { Margin = Padding.Empty };
            int cw = what.ContentWidth;
            what.Add(Ui.Text(L.T("遇到问题时，可将诊断包发给协助排查的人，或附在 GitHub Issues 中。诊断包包含断网保护规则、防火墙、TUN、Clash Verge 服务和自愈任务的状态，出口检测结果，以及最近几次验收和操作的日志。", "When something is wrong, send the diagnostics to whoever helps you, or attach them to a GitHub issue. They hold the state of the protection filters, firewall, TUN, Clash Verge service and watchdog, the exit checks, and the logs of the latest acceptance runs and tasks."),
                cw, Theme.Text, Ui.Pad(0, 0, 0, 6)));
            what.Add(Ui.Text(L.T("诊断包不含节点配置；密码、节点地址和用户名均已替换，公网 IP 只保留前两段。发送前可以先解压查看。", "They hold no node settings: passwords, node addresses and usernames are replaced, and public IPs keep only their first two parts. You can unpack them and look before sending."),
                cw, Theme.Muted, Ui.Pad(0, 0, 0, 12)));
            if (_diagZip != null || _diagError != null)
            {
                var c = new Callout(cw);
                if (_diagZip != null) c.Set(Mark.Ok, L.T("已保存到桌面：", "Saved to the Desktop: ") + Path.GetFileName(_diagZip));
                else c.Set(Mark.Fail, L.T("导出失败：", "Export failed: ") + _diagError);
                what.Add(c);
            }
            var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = Padding.Empty };
            row.Controls.Add(Btn(_diagZip == null ? L.T("导出到桌面", "Export to Desktop") : L.T("再导出一份", "Export again"), ButtonKind.Primary, Theme.GlyphPackage, ExportDiagnostics));
            if (_diagZip != null)
            {
                string zip = _diagZip;
                row.Controls.Add(Btn(L.T("在文件夹中显示", "Show in folder"), ButtonKind.Secondary, Theme.GlyphFolder, () => Shell.RevealInExplorer(zip)));
                row.Controls.Add(Btn(L.T("打开 GitHub Issues", "Open GitHub Issues"), ButtonKind.Ghost, Theme.GlyphLink, () => Shell.Open(Paths.RepoUrl + "/issues")));
            }
            foreach (Control b in row.Controls) b.Margin = Ui.Pad(0, 0, 8, 0);
            what.Add(row);
            col.Controls.Add(what);
        }

        void FillHelp(FlowLayoutPanel col, int w)
        {
            col.Controls.Add(Ui.Text(L.T("无法上网时", "Cannot get online"), w, Theme.Muted, Ui.Pad(2, 0, 0, 8), Theme.Strong));
            LocalState l = _l;
            bool canOff = l != null && l.Deployed && !l.OffFlag;
            Step(col, w, "1", L.T("打开 Clash Verge，等待约 1 分钟", "Open Clash Verge and wait about a minute"), L.T("代理恢复后，网络会自动恢复。", "When the proxy is back, so is the network."),
                Btn(L.T("打开 Clash Verge", "Open Clash Verge"), ButtonKind.Primary, Theme.GlyphOpen, () => { if (_app != null) _app.OpenClashVerge(); }));
            Step(col, w, "2", L.T("仍未恢复：关闭断网保护", "Still down: turn protection off"),
                canOff ? L.T("会弹出管理员确认（UAC），请选择「是」。ClashGuard 的过滤规则将被删除，之后代理断开时，程序会直接使用真实 IP 联网。", "Windows asks for administrator approval (UAC): choose Yes. ClashGuard's filters are removed, and after that programs use your real IP whenever the proxy drops.")
                       : l == null ? L.T("正在检查保护状态…", "Checking protection…") : !l.Deployed ? L.T("尚未部署，无法上网并非 ClashGuard 导致。", "Not installed yet, so ClashGuard is not why you cannot get online.") : L.T("断网保护已关闭。", "Protection is off."),
                canOff ? Btn(L.T("关闭断网保护…", "Turn protection off…"), ButtonKind.Danger, Theme.GlyphPower, () => { if (_app != null) _app.TurnOff(this); }) : null);
            bool shortcut = File.Exists(Shell.EmergencyShortcutPath);
            Step(col, w, "3", L.T("无法打开本程序时", "ClashGuard will not open"), L.T("双击桌面上的「ClashGuard 恢复网络」，在弹窗中选择「是」。它不依赖托盘程序。", "Double-click \"ClashGuard 恢复网络\" on the Desktop and choose Yes in the prompt. It does not need the tray program."),
                Btn(shortcut ? L.T("重新创建桌面快捷方式", "Recreate shortcut") : L.T("在桌面创建快捷方式", "Create shortcut"), ButtonKind.Secondary, Theme.GlyphLink,
                    () => { if (_app != null) _app.CreateShortcut(true); _helpPage.Rebuild(); }));
            string doc = Path.Combine(Paths.ExeDir, "docs", L.T("emergency.md", "emergency.en.md"));
            Step(col, w, "4", L.T("以上方法均无效", "Nothing above worked"), L.T("按照应急说明中的手动步骤操作；可以先通过手机热点查阅资料。", "Follow the manual steps in the emergency guide; a phone hotspot can get you online to read it."),
                Btn(L.T("打开应急说明", "Open the emergency guide"), ButtonKind.Secondary, Theme.GlyphLog, () => Shell.Open(File.Exists(doc) ? doc : Paths.RepoUrl + "/blob/main/docs/" + L.T("emergency.md", "emergency.en.md"))));
            col.Controls.Add(Ui.Text(L.T("其他问题", "Other problems"), w, Theme.Muted, Ui.Pad(2, 12, 0, 8), Theme.Strong));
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
            var t = new Label { Text = title, AutoSize = true, Font = Theme.H2, Location = new Point(tx, Ui.Px(2)), UseMnemonic = false,
                                MaximumSize = new Size(s.ContentWidth - tx - aw, 0) }; // a long (English) title wraps beside the button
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
            if (_settingsPage == null) _settingsPage = new CardPage(L.T("设置", "Settings"), null) { Fill = FillSettings };
            else _settingsPage.Rebuild();
            Show(_settingsPage);
        }

        void FillSettings(FlowLayoutPanel col, int w)
        {
            var general = new Section(w, L.T("常规", "General"));
            bool auto = _app != null && _app.AutostartOn;
            var autoT = new ToggleSwitch { Checked = auto };
            autoT.Click += (s, e) => { if (_app != null) { _app.ToggleAutostart(); autoT.Checked = _app.AutostartOn; } };
            general.Add(Setting(general.ContentWidth, L.T("开机自动启动", "Start at login"), L.T("登录 Windows 后自动在托盘运行，持续检查保护状态和出口。", "Runs in the tray after you sign in to Windows and keeps checking protection and the exit."), autoT, false));
            var alertT = new ToggleSwitch { Checked = _app == null || _app.IpAlertOn };
            alertT.Click += (s, e) => { if (_app != null) { _app.ToggleIpAlert(); alertT.Checked = _app.IpAlertOn; } };
            general.Add(Setting(general.ContentWidth, L.T("海外出口 IP 变化提醒", "Overseas exit IP change alerts"), L.T("住宅服务商更换了 IP，或在 Clash Verge 中选择了其他节点时发出通知；在「管理节点」中手动切换的不提醒。", "Notifies you when the residential provider changes the IP or another node is picked in Clash Verge; switching by hand in Nodes does not alert."), alertT, false));
            var updT = new ToggleSwitch { Checked = _app == null || _app.UpdateCheckOn };
            updT.Click += (s, e) => { if (_app != null) { _app.ToggleUpdateCheck(); updT.Checked = _app.UpdateCheckOn; } };
            general.Add(Setting(general.ContentWidth, L.T("自动检查更新", "Check for updates automatically"), L.T("每天检查一次 GitHub 上是否有新版本，有则在左侧栏和托盘菜单中提示。只连接 GitHub，不发送这台电脑的任何信息。", "Checks GitHub once a day for a new version and shows it in the sidebar and tray menu. It only talks to GitHub and sends nothing about this PC."), updT, false));
            var vergeT = new ToggleSwitch { Checked = _app == null || _app.VergeAcceptanceOn };
            vergeT.Click += (s, e) => { if (_app != null) { _app.ToggleVergeAcceptance(); vergeT.Checked = _app.VergeAcceptanceOn; } };
            general.Add(Setting(general.ContentWidth, L.T("Clash Verge 更新后自动验收", "Acceptance after a Clash Verge update"),
                L.T("发现 Clash Verge 换了版本后，等它运行稳定，在后台运行一次普通验收（不会断网），并通知结果。更新有时会关闭虚拟网卡或服务模式。",
                    "When Clash Verge has a new version, wait until it has settled, run the quiet acceptance tests in the background (no outage) and tell you the result. An update sometimes turns off TUN or service mode."),
                vergeT, false));
            general.Add(Setting(general.ContentWidth, "语言 · Language",
                L.T("界面语言，重新启动 ClashGuard 后生效。「跟随系统」：Windows 为中文时显示中文，否则显示英文。",
                    "The language of ClashGuard; it changes after a restart. Follow Windows: Chinese when Windows is in Chinese, English otherwise."),
                LanguagePicker(), false));
            bool shortcut = File.Exists(Shell.EmergencyShortcutPath);
            general.Add(Setting(general.ContentWidth, L.T("桌面「恢复网络」快捷方式", "Desktop \"Get the network back\" shortcut"),
                (shortcut ? L.T("已在桌面上。", "It is on the Desktop. ") : L.T("桌面上尚未创建。", "Not on the Desktop yet. ")) + L.T("托盘程序无法打开时，双击它即可关闭断网保护。", "If the tray program will not open, double-click it to turn protection off."),
                Btn(shortcut ? L.T("重新创建", "Create again") : L.T("创建", "Create"), ButtonKind.Secondary, Theme.GlyphLink, () => { if (_app != null) _app.CreateShortcut(true); _settingsPage.Rebuild(); }), true));
            col.Controls.Add(general);

            var deploy = new Section(w, L.T("部署", "Setup"));
            int dw = deploy.ContentWidth;
            FlatButton wizard = Btn(L.T("打开部署向导", "Open the setup wizard"), ButtonKind.Secondary, Theme.GlyphRocket, OpenWizard);
            wizard.Enabled = Paths.ScriptsDir != null;
            deploy.Add(Setting(dw, L.T("部署向导", "Setup wizard"), L.T("电脑环境变化或需要从头配置时使用。如果只是添加跳板、更换住宅，使用「管理节点」即可。", "For when the PC changed or you need to start over. To add a jump or change the residential, use Nodes instead."), wizard, false));
            FolderAcl.Result folder = _l != null ? _l.Folder : null;
            if (FolderAcl.ReleaseDir != null || folder != null) // a dev build has no release folder (previews pass one)
            {
                bool bad = folder != null && folder.Writers.Count > 0;
                FlatButton fix = Btn(L.T("收紧权限", "Tighten"), bad ? ButtonKind.Primary : ButtonKind.Secondary, Theme.GlyphLock,
                    () => { if (_app != null) _app.HardenFolder(this); });
                fix.Enabled = bad && folder.Refuse == null && Paths.ScriptsDir != null;
                string text =
                    folder == null ? L.T("正在检查…", "Checking…") :
                    folder.Error != null ? L.T("检查失败：", "Check failed: ") + folder.Error :
                    !bad ? L.T("只有管理员、系统和你的账户可以修改程序文件夹，其他账户只能读取和运行。", "Only administrators, SYSTEM and your account can change the program folder; other accounts can only read and run it.") :
                    L.T("其他账户（", "Other accounts (") + string.Join(L.T("、", ", "), folder.Writers) + L.T("）也能修改程序文件夹。ClashGuard 会以管理员身份运行其中的脚本，", ") can change the program folder. ClashGuard runs its scripts as administrator, ") +
                    L.T("开启保护时还会把其中的脚本交给系统任务定时运行，因此应只允许管理员、系统和你的账户修改。", "and with protection on, a system task runs them on a schedule, so only administrators, SYSTEM and your account should be able to change it.") +
                    (folder.Refuse != null ? L.T("\n无法自动收紧：", "\nCannot tighten it automatically: ") + folder.Refuse + L.T("。请把 ClashGuard 移到单独的文件夹（例如 D:\\ClashGuard）后重新打开。", ". Move ClashGuard to a folder of its own (such as D:\\ClashGuard) and open it again.") : "");
                deploy.Add(Setting(dw, L.T("程序文件夹权限", "Program folder permissions"), text, fix, false));
            }
            bool canRestore = _app == null || _app.RestoreAvailable;
            FlatButton restoreBtn = Btn(L.T("恢复到部署前…", "Restore…"), ButtonKind.Danger, Theme.GlyphUndo, () => { if (_app != null) _app.ConfirmRestore(this); });
            restoreBtn.Enabled = canRestore;
            deploy.Add(Setting(dw, L.T("恢复到部署前", "Restore the pre-install state"),
                L.T("删除 ClashGuard 的过滤规则、自愈任务和直连程序列表（旧版修改过的防火墙设置也一并还原），Clash Verge 配置恢复为部署前的备份（部署前使用 v2rayN 的会切换回去）。如果只是想临时关闭保护，使用概览中的开关即可。", "Removes ClashGuard's filters, watchdog tasks and direct program list (and undoes firewall settings changed by old versions), and puts back the Clash Verge profile from before the install (switching back to v2rayN if it was in use). To turn protection off for a while, use the switch on the overview instead.") +
                (canRestore ? "" : L.T("\n未找到部署前的备份。", "\nNo backup from before the install was found.")), restoreBtn, true));
            col.Controls.Add(deploy);

            var about = new Section(w, L.T("关于", "About")) { Margin = Padding.Empty };
            Release upd = _app != null ? _app.UpdateAvailable : _previewUpdate;
            FlatButton check = upd != null
                ? Btn(L.T("更新到 ", "Update to ") + upd.Tag, ButtonKind.Primary, Theme.GlyphDownload, () => { if (_app != null) _app.StartUpdate(this); })
                : Btn(L.T("检查更新", "Check for updates"), ButtonKind.Secondary, Theme.GlyphRefresh, () => { if (_app != null) _app.CheckForUpdate(true, this); });
            about.Add(Setting(about.ContentWidth, "ClashGuard " + App.Version + L.T(" · MIT 许可", " · MIT license"),
                upd != null ? L.T("GitHub 上有新版本 ", "GitHub has a new version, ") + upd.Tag + L.T("。更新会替换程序文件夹中的文件，节点和设置均会保留。", ". Updating replaces the files in the program folder and keeps nodes and settings.") : L.T("新版本发布在 GitHub 上；更新会替换程序文件夹中的文件，节点和设置均会保留。", "New versions come out on GitHub; updating replaces the files in the program folder and keeps nodes and settings."),
                check, false));
            about.Add(Ui.Text(L.T("程序：", "Program: ") + Paths.ExeDir + L.T("\n数据：", "\nData: ") + Paths.DataDir, about.ContentWidth, Theme.Muted, Ui.Pad(0, 0, 0, 12)));
            var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, MaximumSize = new Size(about.ContentWidth, 0), Margin = Padding.Empty };
            row.Controls.Add(Btn(L.T("GitHub 主页", "GitHub page"), ButtonKind.Secondary, Theme.GlyphLink, () => Shell.Open(Paths.RepoUrl)));
            row.Controls.Add(Btn(L.T("程序文件夹", "Program folder"), ButtonKind.Ghost, Theme.GlyphFolder, () => Shell.Open(Paths.ExeDir)));
            row.Controls.Add(Btn(L.T("数据文件夹", "Data folder"), ButtonKind.Ghost, Theme.GlyphFolder, () => Shell.Open(Paths.DataDir)));
            row.Controls.Add(Btn(L.T("退出 ClashGuard", "Quit ClashGuard"), ButtonKind.Ghost, Theme.GlyphCancel, () => { if (_app != null) _app.Quit(); }));
            foreach (Control b in row.Controls) b.Margin = Ui.Pad(0, 0, 8, 0);
            about.Add(row);
            col.Controls.Add(about);
        }

        /// <summary>One button showing the saved choice (跟随系统 / 中文 / English); a click lists the three.</summary>
        Control LanguagePicker()
        {
            string current = L.Choice;
            string[][] choices =
            {
                new[] { L.Auto, L.T("跟随系统", "Follow Windows") },
                new[] { L.Chinese, "中文" },
                new[] { L.EnglishCode, "English" },
            };
            string label = choices.First(c => c[0] == current)[1];
            var b = new FlatButton(label + "  ▾", ButtonKind.Secondary, Theme.GlyphGlobe);
            var menu = new ContextMenuStrip();
            MenuRenderer.Apply(menu);
            foreach (string[] c in choices)
            {
                string code = c[0];
                var it = new ToolStripMenuItem(c[1]) { Checked = code == current };
                it.Click += (s, e) => ChooseLanguage(code);
                menu.Items.Add(it);
                MenuRenderer.Item(it);
            }
            b.Click += (s, e) => menu.Show(b, new Point(0, b.Height));
            b.Disposed += (s, e) => menu.Dispose();
            return b;
        }

        void ChooseLanguage(string code)
        {
            if (code == L.Choice) return;
            try { L.SetChoice(code); }
            catch (Exception e)
            {
                Dialog.Show(this, L.T("设置失败：", "Could not save the setting: ") + e.Message, "ClashGuard");
                return;
            }
            _settingsPage.Rebuild();
            if (L.EnglishFor(code) == L.English) return; // the same language on this machine
            // Both languages: the reader may only know the one being switched to.
            if (Dialog.Show(this, "切换语言需要重新启动 ClashGuard。现在重新启动吗？\nClashGuard needs a restart to switch the language. Restart now?",
                    "ClashGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1,
                    "重新启动 · Restart", "稍后 · Later") == DialogResult.Yes && _app != null)
                _app.Restart();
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
            var bannerLink = new FlatButton(L.T("打开 ClashGuard 所在文件夹", "Open ClashGuard's folder"), ButtonKind.Ghost, Theme.GlyphFolder) { Margin = Padding.Empty };
            bannerLink.Click += (s, e) => Shell.Open(Paths.ExeDir);
            _banner.Controls.Add(bannerText);
            _banner.Controls.Add(bannerLink);
            _main.Controls.Add(_banner);

            // Shown when the overseas exit IP changed without a switch in 管理节点, until dismissed.
            _notice = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Ui.Pad(0, 0, 0, 8), Visible = false };
            _noticeText = new Callout(w) { Margin = Ui.Pad(0, 0, 0, 4) };
            var noticeRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Padding.Empty };
            var noticeOk = new FlatButton(L.T("知道了", "Got it"), ButtonKind.Ghost, Theme.GlyphCheck) { Margin = Ui.Pad(0, 0, 4, 0) };
            noticeOk.Click += (s, e) => { if (_app != null) _app.DismissExitNotice(); };
            var noticeNodes = new FlatButton(L.T("打开管理节点", "Open Nodes"), ButtonKind.Ghost, Theme.GlyphSwitch) { Margin = Padding.Empty };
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
            _refresh = new FlatButton(L.T("立即检查", "Check now"), ButtonKind.Ghost, Theme.GlyphRefresh) { Margin = Padding.Empty };
            _refresh.Click += (s, e) => { if (_app != null) _app.RefreshNow(); };
            _hide = new FlatButton(_hideIps ? L.T("显示 IP", "Show IP") : L.T("隐藏 IP", "Hide IP"), ButtonKind.Ghost, _hideIps ? Theme.GlyphView : Theme.GlyphHide) { Margin = Padding.Empty };
            _hide.Click += (s, e) => ToggleHideIps();
            _pageTips.SetToolTip(_hide, L.T("隐藏界面上的 IP 地址，便于截图分享", "Hides IP addresses on screen, for sharing screenshots"));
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
            _kSuper = SiteTile(SiteSuper, L.T("IPSuper 安全分", "IPSuper safety score"), tw, L.T("查看报告", "View report"));
            _kSuper.HigherIsBetter = true;
            _kPure = SiteTile(SitePure, L.T("IPPure 纯净度", "IPPure cleanliness"), tw, L.T("打开", "Open"));
            _kTrust = SiteTile(SiteCoffee, L.T("Claude 信任评分", "Claude trust score"), tw, L.T("打开", "Open"));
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
            _pageTips.SetToolTip(_kSuper, L.T("IPSuper 综合安全分：汇总多个 IP 库加权得出，0-100，越高越好（80 以上为安全，50 以下为危险）。它的查询接口有防机器人校验，程序不直接调用：点击后在右侧打开它的页面（自动查询当前出口），结果会记录在这里", "IPSuper's overall safety score, weighted from several IP databases: 0-100, higher is better (80 and up is safe, under 50 dangerous). Its lookup has a bot check, so ClashGuard does not call it directly: click to open its page on the right (it looks up the current exit), and the result is recorded here"));
            _pageTips.SetToolTip(_kPure, L.T("IPPure 风险系数：0-100，越低越纯净（my.ippure.com 公开接口）。点击后在右侧打开 ippure.com", "IPPure risk score: 0-100, lower is cleaner (my.ippure.com's public API). Click to open ippure.com on the right"));
            _pageTips.SetToolTip(_kTrust, L.T("ip.net.coffee 的 Claude 信任评分：0-100，越高越可信，同时检查 VPN、代理、Tor 和滥用记录。点击后在右侧打开它的 Claude 检测页", "ip.net.coffee's Claude trust score: 0-100, higher is more trusted; it also checks for VPN, proxy, Tor and abuse records. Click to open its Claude check page on the right"));
            _main.Controls.Add(figures);

            // what each site sees
            int lw = LabelWidth(new[] { L.T("海外网站", "Overseas sites"), L.T("国内网站", "Domestic sites"), L.T("IP 类型", "IP type") }, Theme.Body, new[] { "IPPure · ip-api", "Cloudflare" }, Theme.Small);
            _exitCard = new Section(colW, L.T("各网站看到的出口", "The exit each site sees")) { Margin = Padding.Empty };
            int cw = _exitCard.ContentWidth;
            _rOverseas = Row(_exitCard, cw, lw, L.T("海外网站", "Overseas sites"), "Cloudflare");
            _rClaude = Row(_exitCard, cw, lw, "Claude", "claude.ai");
            _rType = Row(_exitCard, cw, lw, L.T("IP 类型", "IP type"), "IPPure · ip-api");
            _rDomestic = Row(_exitCard, cw, lw, L.T("国内网站", "Domestic sites"), "ipip.net");
            _rDomestic.Last = true;
            _pageTips.SetToolTip(_rType, L.T("住宅还是机房：由 IPPure 和 ip-api.com 分别查询。原生 IP：注册地与所在国家一致；广播 IP：从其他地区宣告而来", "Residential or datacenter: looked up at IPPure and ip-api.com separately. Native IP: registered in the country where it is; broadcast IP: announced from elsewhere"));

            // the protection switch, what keeps it running, the DNS and WebRTC leak checks
            _protCard = new Section(colW) { Margin = Padding.Empty };
            int pw = _protCard.ContentWidth;
            _protRow = new Panel { Width = pw, Margin = Padding.Empty };
            _protTitle = new Label { Text = L.T("断网保护", "Protection"), AutoSize = true, Font = Theme.H2, Location = new Point(0, 0) };
            _protText = new Label { AutoSize = true, ForeColor = Theme.Muted, MaximumSize = new Size(pw - Ui.Px(64), 0), UseMnemonic = false };
            _toggle = new ToggleSwitch();
            _toggle.Click += (s, e) => { if (_app != null) _app.ToggleProtection(this); };
            _deploy = new FlatButton(L.T("开始部署", "Start setup"), ButtonKind.Primary, Theme.GlyphPlay) { Visible = false, Margin = Padding.Empty };
            _deploy.Click += (s, e) => { if (_app != null) _app.ToggleProtection(this); };
            _pause = new FlatButton(L.T("暂停…", "Pause…"), ButtonKind.Secondary, Theme.GlyphPause) { Visible = false, Margin = Padding.Empty };
            _pause.Click += (s, e) => PauseClicked();
            _pageTips.SetToolTip(_pause, L.T("暂时关闭断网保护，到时间后自动恢复（例如更新系统、使用需要直连的程序时）",
                                             "Turn protection off for a while; it comes back on by itself (for a system update, or a program that needs a direct connection)"));
            _protRow.Controls.Add(_protTitle);
            _protRow.Controls.Add(_protText);
            _protRow.Controls.Add(_toggle);
            _protRow.Controls.Add(_deploy);
            _protRow.Controls.Add(_pause);
            _protCard.Add(_protRow);
            _protCard.Add(Divider(pw));
            _states = new StatusLine[StateRows.Length];
            int slw = LabelWidth(StateRows.Concat(new[] { "DNS", "WebRTC" }), Theme.Body, new string[0], Theme.Small);
            for (int i = 0; i < StateRows.Length; i++) _states[i] = AddRow(_protCard, StateRows[i], slw);
            _protCard.Add(Divider(pw));

            var leakHead = new Panel { Width = pw, Height = Ui.Px(32), Margin = Ui.Pad(0, 0, 0, 2) };
            leakHead.Controls.Add(new Label { Text = L.T("防泄漏", "Leak guards"), AutoSize = true, Font = Theme.Strong, Location = new Point(0, Ui.Px(7)) });
            var recheck = new FlatButton(L.T("网页复查", "Check on the web"), ButtonKind.Ghost, Theme.GlyphGlobe) { Margin = Padding.Empty };
            recheck.Click += (s, e) => OpenSite(SiteCoffee.Key);
            _pageTips.SetToolTip(recheck, L.T("在右侧打开 ip.net.coffee 的检测页，它同样检测 DNS 和 WebRTC 泄漏", "Opens ip.net.coffee's check page on the right; it checks DNS and WebRTC leaks too"));
            recheck.Location = new Point(pw - recheck.Width, (leakHead.Height - recheck.Height) / 2);
            leakHead.Controls.Add(recheck);
            _protCard.Add(leakHead);
            _dnsLine = AddRow(_protCard, "DNS", slw);
            _rtcLine = AddRow(_protCard, "WebRTC", slw);
            _dnsLine.QuietTail = _rtcLine.QuietTail = true;
            _pageTips.SetToolTip(_dnsLine, L.T("DNS 泄漏测试（bash.ws，每 30 分钟一次）：经代理访问几个一次性域名，查看是哪些 DNS 服务器解析了它们；出现国内 DNS 服务器即为泄漏。", "DNS leak test (bash.ws, every 30 minutes): looks up a few one-off domains through the proxy and sees which DNS servers resolved them; a domestic DNS server means a leak. ") +
                                           L.T("另外通过一个随机域名确认本机 DNS 由 Clash 接管（fake-ip），查询不会直接发给运营商。", "A random domain also confirms that Clash handles this PC's DNS (fake-ip), so queries do not go straight to the ISP."));
            _pageTips.SetToolTip(_rtcLine, L.T("每 5 分钟经虚拟网卡向海外 STUN 服务器发送请求（浏览器的 WebRTC、QUIC 正是这样使用 UDP），并以国内 STUN 作对照：海外服务器只应看到住宅出口，或没有响应。", "Every 5 minutes, sends requests through the virtual adapter to overseas STUN servers (the way browsers' WebRTC and QUIC use UDP), with a domestic STUN server for comparison: overseas servers should see only the residential exit, or not answer. ") +
                                           L.T("同时检查部署时为 Chrome、Edge 和 Firefox 设置的 WebRTC 限制。", "It also checks the WebRTC limits set for Chrome, Edge and Firefox at install time."));

            // the programs set to go direct, around the proxy and with the real IP
            _directAdd = new FlatButton(L.T("添加程序…", "Add program…"), ButtonKind.Ghost, Theme.GlyphAdd) { Margin = Padding.Empty };
            _directAdd.Click += (s, e) => AddDirectApp();
            _pageTips.SetToolTip(_directAdd, L.T("选择一个程序（.exe），允许它绕过断网保护直接联网", "Pick a program (.exe) to let it go online directly, around protection"));
            _directCard = new Section(colW, L.T("直连程序", "Direct programs"),
                L.T("列表中的程序不受断网保护限制，可以绕过代理、使用真实 IP 联网。适用于 ToDesk、Steam 等被断网保护拦截后无法正常使用的程序。", "Programs on this list are not held by protection: they may bypass the proxy and use the real IP. For programs like ToDesk and Steam that do not work when protection blocks them."),
                _directAdd) { Margin = Padding.Empty };
            _directList = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
            _directCard.Add(_directList);
            _directShown = null;

            _sideBySide = wide;
            if (wide)
            {
                // left: what the sites see, then the direct programs; right: the protection
                var cols = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Padding.Empty };
                FlowLayoutPanel left = Column(), right = Column();
                left.Margin = new Padding(0, 0, Gap, 0);
                _exitCard.Margin = new Padding(0, 0, 0, Gap);
                left.Controls.Add(_exitCard);
                left.Controls.Add(_directCard);
                right.Controls.Add(_protCard);
                cols.Controls.Add(left);
                cols.Controls.Add(right);
                _main.Controls.Add(cols);
            }
            else
            {
                _protCard.Margin = new Padding(0, 0, 0, Gap);
                _exitCard.Margin = new Padding(0, 0, 0, Gap);
                _main.Controls.Add(_protCard);
                _main.Controls.Add(_exitCard);
                _main.Controls.Add(_directCard);
            }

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
        /// Side by side, the two columns under the scores end on the same line: the last card
        /// of the shorter one grows (again whenever what they show changes).
        /// </summary>
        void Balance()
        {
            if (!_sideBySide || _exitCard == null) return;
            var free = new Size(_exitCard.Width, 0);
            _directCard.MinimumSize = free;
            _protCard.MinimumSize = free;
            int direct = _directCard.GetPreferredSize(Size.Empty).Height;
            int left = _exitCard.GetPreferredSize(Size.Empty).Height + _exitCard.Margin.Vertical + direct;
            int right = _protCard.GetPreferredSize(Size.Empty).Height;
            if (left < right) _directCard.MinimumSize = new Size(free.Width, direct + right - left);
            else _protCard.MinimumSize = new Size(free.Width, left);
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
            v.Set(Mark.Wait, L.T("检查中…", "Checking…"));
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
            _hide.Text = _hideIps ? L.T("显示 IP", "Show IP") : L.T("隐藏 IP", "Hide IP");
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
            _checked.Text = busy ? L.T("正在检查…", "Checking…") : x != null ? L.T("上次检查 ", "Last check ") + x.Time.ToString("HH:mm:ss") : "";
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
            DrawSideStatus();
            DrawRecords();

            // runtime
            if (l != null)
            {
                _states[0].Set(l.TunUp ? Mark.Ok : Mark.Fail, l.TunUp ? L.T("已连接（Meta）", "Connected (Meta)") : L.T("未连接", "Not connected"));
                _states[1].Set(!l.ServiceInstalled ? Mark.Fail : l.ServiceRunning ? Mark.Ok : Mark.Fail,
                    !l.ServiceInstalled ? L.T("未安装", "Not installed") : l.ServiceRunning ? L.T("运行中", "Running") : L.T("已停止", "Stopped"));
                Mark wm;
                string wt = Watchdog(l, out wm);
                _states[2].Set(wm, wt);
            }
            SetDnsRow(x, busy);
            SetWebRtcRow(x, l, busy);
            DrawDirect(l);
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

            var pc = new RouteMap.Stop { Glyph = Theme.GlyphPc, Title = L.T("这台电脑", "This PC") };
            if (dom != null && dom.Ok) { pc.Mark = Mark.Ok; pc.Line1 = M(dom.Ip); pc.Line2 = dom.Where; }
            else { pc.Line1 = dom == null ? L.T("检查中…", "Checking…") : L.T("国内网站无法访问", "Domestic sites unreachable"); pc.Line2 = L.T("国内 IP", "Domestic IP"); }

            var nic = new RouteMap.Stop { Glyph = Theme.GlyphLock, Title = L.T("虚拟网卡 TUN", "Virtual adapter TUN") };
            if (l == null) nic.Line1 = L.T("检查中…", "Checking…");
            else if (tun) { nic.Mark = Mark.Ok; nic.Line1 = L.T("已连接", "Connected"); nic.Line2 = l.ServiceRunning ? L.T("Clash Verge 服务运行中", "Clash Verge service running") : L.T("Clash Verge 服务未运行", "Clash Verge service not running"); }
            else { nic.Mark = deployed ? Mark.Fail : Mark.Wait; nic.Line1 = L.T("未连接", "Not connected"); nic.Line2 = deployed ? L.T("请在 Clash Verge 中开启虚拟网卡模式", "Turn on TUN mode in Clash Verge") : L.T("尚未部署", "Not installed"); }

            var exit = new RouteMap.Stop { Glyph = Theme.GlyphPin2, Title = L.T("代理出口", "Proxy exit") };
            string kind = ExitKind(x);
            if (exitOk)
            {
                exit.Mark = kind == L.T("机房", "Datacenter") ? Mark.Warn : Mark.Ok;
                exit.Line1 = M(ovs.Ip);
                exit.Line2 = ovs.Country + (ovs.Country.Length > 0 && kind.Length > 0 ? " · " : "") + kind;
            }
            else if (leak) { exit.Mark = Mark.Fail; exit.Line1 = L.T("已被绕过", "Bypassed"); }
            else if (ovs != null) { exit.Mark = tun ? Mark.Fail : Mark.Wait; exit.Line1 = L.T("无法连接", "Cannot connect"); exit.Line2 = ovs.Error; }
            else exit.Line1 = L.T("检查中…", "Checking…");

            var site = new RouteMap.Stop { Glyph = Theme.GlyphGlobe, Title = L.T("海外网站", "Overseas sites") };
            if (leak) { site.Mark = Mark.Fail; site.Line1 = L.T("看到的是国内 IP", "Sees the domestic IP"); }
            else if (exitOk)
            {
                StunReply udp = x.Udp == null ? null : Probe.UdpLeak(x);
                site.Mark = udp != null ? Mark.Fail : Mark.Ok;
                site.Line1 = L.T("只看到出口 IP", "Sees only the exit IP");
                site.Line2 = x.Udp == null ? "" : udp != null ? L.T("WebRTC 泄漏了真实 IP", "WebRTC leaked the real IP") : L.T("WebRTC、QUIC 无泄漏", "WebRTC, QUIC: no leak");
            }
            else { site.Line1 = ovs == null ? L.T("检查中…", "Checking…") : L.T("无法访问", "Unreachable"); site.Line2 = ovs != null && guard ? L.T("真实 IP 同样无法外出", "The real IP cannot get out either") : ""; }

            var links = new RouteMap.Link[3];
            var marks = new Mark[3];
            var notes = new string[3];
            if (tun) links[0] = RouteMap.Link.Flow;
            else if (guard) { links[0] = RouteMap.Link.Cut; marks[0] = Mark.Warn; notes[0] = L.T("已断网，未泄漏 IP", "Cut off, the IP did not leak"); }
            else if (deployed) { links[0] = RouteMap.Link.Cut; marks[0] = Mark.Fail; notes[0] = L.T("未连接", "Not connected"); }
            if (tun && exitOk) links[1] = RouteMap.Link.Flow;
            else if (tun && ovs != null && !ovs.Ok) { links[1] = RouteMap.Link.Cut; marks[1] = guard ? Mark.Warn : Mark.Fail; notes[1] = L.T("出口无法连接", "The exit cannot connect"); }
            if (exitOk) links[2] = RouteMap.Link.Flow;
            _route.Set(new[] { pc, nic, exit, site }, links, marks, notes, leak ? L.T("流量绕过了代理：海外网站看到的是国内 IP", "Traffic went around the proxy: overseas sites see the domestic IP") : null);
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
            if (pureRes != false && apiRes != false) return apiOk && t.Mobile ? L.T("移动网络", "Mobile network") : L.T("住宅", "Residential");
            if (pureRes != true && apiRes != true) return L.T("机房", "Datacenter");
            return L.T("住宅或机房", "Residential or datacenter");
        }

        /// <summary>暂停…: a menu of durations; 立即恢复 while paused.</summary>
        void PauseClicked()
        {
            if (_app == null) return;
            LocalState l = _app.Local;
            if (l != null && l.Deployed && l.Paused)
            {
                _app.ResumeProtection(this);
                return;
            }
            if (_pauseMenu == null)
            {
                _pauseMenu = new ContextMenuStrip();
                MenuRenderer.Apply(_pauseMenu);
                foreach (int m in TrayApp.PauseChoices)
                {
                    int minutes = m;
                    var it = new ToolStripMenuItem(L.T("暂停 ", "Pause for ") + ScriptAction.Duration(minutes));
                    it.Click += (s, e) => { if (_app != null) _app.PauseProtection(this, minutes); };
                    _pauseMenu.Items.Add(it);
                    MenuRenderer.Item(it);
                }
            }
            _pauseMenu.Show(_pause, new Point(0, _pause.Height));
        }

        void DrawProtection(LocalState l)
        {
            bool deployed = l != null && l.Deployed;
            bool on = deployed && !l.OffFlag && l.KillSwitchOn;
            bool paused = deployed && l.Paused;
            _protText.Text = l == null ? L.T("正在检查…", "Checking…") :
                !l.Deployed ? L.T("尚未部署。部署后，代理一旦断开就会自动断网，不会泄漏真实 IP。", "Not installed yet. Once installed, the network is cut as soon as the proxy drops, so the real IP does not leak.") :
                l.OffFlag ? L.T("已关闭：代理断开时，程序会直接使用真实 IP 联网。\n打开开关即可重新开启保护。", "Off: when the proxy drops, programs use your real IP.\nTurn the switch on to protect again.") :
                paused ? (l.PauseUntil.Value > DateTime.Now
                             ? L.T("已暂停，" + l.PauseUntil.Value.ToString("HH:mm") + " 自动恢复（" + Probe.PauseLeft(l.PauseUntil.Value) + "）。\n暂停期间代理断开时，程序会直接使用真实 IP 联网。",
                                   "Paused until " + l.PauseUntil.Value.ToString("HH:mm") + " (" + Probe.PauseLeft(l.PauseUntil.Value) + ").\nWhile paused, programs use your real IP if the proxy drops.")
                             : L.T("暂停已结束，自愈任务正在恢复保护…", "The pause is over; the watchdog is turning protection back on…")) :
                l.KillSwitchOn ? L.T("已开启：代理断开时自动断网。\n", "On: the network is cut when the proxy drops.\n") + l.KillSwitchDetail :
                l.KillSwitchReadError != null ? L.T("无法读取断网保护规则的状态（", "The protection filters cannot be read (") + l.KillSwitchReadError + L.T("）。", ").") :
                L.T("异常：", "Fault: ") + l.KillSwitchDetail + L.T("。\n打开开关即可重新开启保护。", ".\nTurn the switch on to protect again.");
            _protText.ForeColor = l != null && l.Deployed && !l.OffFlag && !paused && l.KillSwitchMissing ? Theme.BadText : Theme.Muted;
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
            // 暂停… while on, 立即恢复 while paused: under the text.
            bool showPause = on || paused;
            _pause.Visible = showPause;
            if (showPause)
            {
                _pause.Text = paused ? L.T("立即恢复", "Resume now") : L.T("暂停…", "Pause…");
                _pause.Glyph = paused ? Theme.GlyphPlay : Theme.GlyphPause;
                _pause.Kind = paused ? ButtonKind.Primary : ButtonKind.Secondary;
                _pause.Enabled = Paths.ScriptsDir != null;
                _pause.Location = new Point(0, _protText.Bottom + Ui.Px(10));
            }
            int h = Math.Max(showPause ? _pause.Bottom : _protText.Bottom, right.Height);
            right.Location = new Point(_protRow.Width - right.Width, Math.Max(0, (h - right.Height) / 2));
            _protRow.Height = h + Ui.Px(2);
        }

        // ------------------------------------------------------------ the figures

        static Color ScoreColor(int score) { return score < 30 ? Theme.Good : score < IpPure.RiskyScore ? Theme.Warn : Theme.Bad; }

        static Color TrustColor(int score) { return score >= 50 ? Theme.Good : score >= 25 ? Theme.Warn : Theme.Bad; }

        /// <summary>Why there is nothing to show yet, for a figure that needs the overseas exit.</summary>
        static string Pending(ExitState x, bool busy)
        {
            if (x == null || x.Overseas == null) return busy ? L.T("检查中…", "Checking…") : L.T("等待检查", "Waiting for a check");
            if (!x.Overseas.Ok) return L.T("海外出口无法连接", "The overseas exit cannot connect");
            if (Probe.IsLeak(x)) return L.T("出口泄漏时暂停查询", "Lookups pause while the exit leaks");
            return busy ? L.T("检查中…", "Checking…") : L.T("尚无结果", "No result yet");
        }

        static string When(DateTime t)
        {
            TimeSpan ago = DateTime.Now - t;
            return ago.TotalMinutes < 1 ? L.T("刚刚", "just now") : t.Date == DateTime.Today ? L.T("今天 ", "today ") + t.ToString("HH:mm") : t.ToString("MM-dd HH:mm");
        }

        /// <summary>IPSuper's score, as its page showed it last for the exit in use now.</summary>
        void DrawSuper(ExitState x)
        {
            IpSuperResult r = IpSuperResult.Last;
            bool current = r != null && x != null && x.Overseas != null && x.Overseas.Ok && r.Ip == x.Overseas.Ip;
            if (!current)
            {
                _kSuper.Set(L.T("去查询", "Look up"), Theme.Accent, r == null ? L.T("点击查询当前出口", "Click to look up the current exit") : L.T("出口已变化，点击重新查询", "The exit changed; click to look it up again"));
                return;
            }
            var parts = new List<string>();
            if (r.Badge.Length > 0) parts.Add(r.BadgeText);
            if (r.Threats.Length > 0) parts.Add(L.T("威胁 ", "Threats ") + r.Threats);
            parts.Add(L.T(When(r.Time) + " 查询", "looked up " + When(r.Time)));
            _kSuper.Set(r.Score, r.Color, string.Join(" · ", parts), "/ 100", r.ScoreValue);
        }

        void DrawPure(ExitState x, bool busy)
        {
            IpPure p = Probe.CurrentPure(x);
            if (p == null) { _kPure.Set("—", Theme.Faint, Pending(x, busy)); return; }
            if (!p.Ok) { _kPure.Set("—", Theme.Faint, L.T("IPPure 查询失败（", "IPPure lookup failed (") + p.Error + L.T("）", ")")); return; }
            if (p.Score < 0) { _kPure.Set("—", Theme.Faint, L.T("IPPure 不对此 IP 评分（IPv6）", "IPPure does not score this IP (IPv6)")); return; }
            _kPure.Set(p.Score.ToString(), ScoreColor(p.Score),
                L.T("风险系数 · ", "Risk score · ") + p.ScoreWord + (p.Ip != p.ForIp ? L.T(" · 其看到的 IP 不同", " · it saw a different IP") : ""), "/ 100", p.Score);
        }

        void DrawTrust(ExitState x, bool busy)
        {
            IpTrust t = Probe.CurrentTrust(x);
            if (t == null) { _kTrust.Set("—", Theme.Faint, Pending(x, busy)); return; }
            if (!t.Ok) { _kTrust.Set("—", Theme.Faint, L.T("查询失败（", "Lookup failed (") + t.Error + L.T("）", ")")); return; }
            if (t.Score < 0) { _kTrust.Set("—", Theme.Faint, L.T("ip.net.coffee 未对此 IP 评分", "ip.net.coffee did not score this IP")); return; }
            List<string> flags = t.Flags;
            _kTrust.Set(t.Score.ToString(), TrustColor(t.Score),
                t.ScoreWord + " · " + (flags.Count > 0 ? L.T("标记为 ", "Flagged as ") + string.Join(L.T("、", ", "), flags) : L.T("无 VPN、代理、滥用记录", "No VPN, proxy or abuse record")), "/ 100", t.Score);
        }

        // ------------------------------------------------------------ the rows

        void SetExit(SourceRow row, ExitInfo e, bool busy, bool leak)
        {
            if (e == null) { row.Set(Mark.Wait, busy ? L.T("检查中…", "Checking…") : "—"); return; }
            if (!e.Ok) { row.Set(Mark.Fail, L.T("无法连接（", "Cannot connect (") + e.Error + L.T("）", ")")); return; }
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
            if (c == null) { _rClaude.Set(Mark.Wait, busy ? L.T("检查中…", "Checking…") : L.T("每 5 分钟检查一次", "Checked every 5 minutes")); return; }
            if (!c.Ok) { _rClaude.Set(Mark.Warn, L.T("查询失败（", "Lookup failed (") + c.Error + L.T("）", ")")); return; }
            bool leak = Probe.ClaudeLeak(x);
            bool region = c.Country == "HK" || c.Country == "MO";
            bool differs = !leak && x.Overseas != null && x.Overseas.Ok && x.Overseas.Ip != c.Ip;
            string note = leak ? L.T("（并非住宅出口！）", " (not the residential exit!)") : region ? L.T("（Claude 不支持该地区）", " (Claude does not support this region)") : differs ? L.T("（与海外网站看到的不同）", " (not what overseas sites see)") : "";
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
                _rType.Set(Mark.Wait, t != null && !t.Ok ? L.T("查询失败（", "Lookup failed (") + t.Error + L.T("）", ")") : Pending(x, busy));
                return;
            }
            bool? pureRes = pureOk ? p.Residential : (bool?)null;
            bool? apiRes = apiOk ? !t.Hosting : (bool?)null;
            string what, why;
            Mark mark;
            string by = pureOk && apiOk ? L.T("IPPure、ip-api 结论一致", "IPPure and ip-api agree") : pureOk ? L.T("依据 IPPure", "Per IPPure") : L.T("依据 ip-api", "Per ip-api");
            if (pureRes != false && apiRes != false) { what = apiOk && t.Mobile ? L.T("移动网络", "Mobile network") : L.T("住宅", "Residential"); mark = Mark.Ok; why = by; }
            else if (pureRes != true && apiRes != true) { what = L.T("机房 IP（数据中心）", "Datacenter IP"); mark = Mark.Warn; why = by; }
            else
            {
                what = L.T("结论不一致", "They disagree");
                mark = Mark.Warn;
                why = L.T("IPPure 判断为", "IPPure says ") + (pureRes == true ? L.T("住宅", "Residential") : L.T("机房", "Datacenter")) + L.T("，ip-api 判断为", ", ip-api says ") + (apiRes == true ? L.T("住宅", "Residential") : L.T("机房", "Datacenter"));
            }
            if (pureOk) what += " · " + (p.Broadcast ? L.T("广播 IP", "Broadcast IP") : L.T("原生 IP", "Native IP"));
            if (apiOk && t.Proxy) { why += L.T(" · 被标记为代理", " · flagged as a proxy"); mark = Mark.Warn; }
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
            string local = d.FakeIp == true ? L.T("本机 DNS 由 Clash 接管（fake-ip）", "Clash handles this PC's DNS (fake-ip)") :
                           d.FakeIp == false ? L.T("本机 DNS 未经过 Clash（解析结果为 ", "This PC's DNS does not go through Clash (the answer is ") + M(d.FakeIpAnswer) + L.T("）", ")") :
                           L.T("本机 DNS 无应答（", "This PC's DNS does not answer (") + d.FakeIpAnswer + L.T("）", ")");
            if (!d.Ok)
            {
                _dnsLine.Set(d.FakeIp == true ? Mark.Ok : Mark.Warn, (d.FakeIp == true ? L.T("未经过运营商 DNS", "Not through the ISP's DNS") : L.T("无法确认", "Cannot confirm")) + "\n" + local + L.T("\n泄漏测试未完成（", "\nThe leak test did not finish (") + d.Error + L.T("），稍后将重试", "); it will be retried"));
                return;
            }
            // one line per country and network, the domestic ones first
            string[] seen = d.Servers.GroupBy(v => v.Country + "|" + v.Org).OrderBy(g => g.First().Country == "CN" ? 0 : 1).Select(g =>
            {
                DnsServer v = g.First();
                return (v.Country.Length > 0 ? v.Country : "?") + (v.Org.Length > 0 ? " · " + v.Org : "") + (g.Count() > 1 ? L.T("（" + g.Count() + " 个）", " (" + g.Count() + ")") : "");
            }).ToArray();
            string who = seen.Length > 1 ? "\n" + string.Join("\n", seen) : string.Join("", seen);
            if (d.Leak) { _dnsLine.Set(Mark.Fail, L.T("泄漏：国内 DNS 服务器参与了解析\n解析服务器：", "Leak: domestic DNS servers took part\nResolvers: ") + who); return; }
            if (d.Servers.Count == 0) { _dnsLine.Set(Mark.Warn, L.T("无法确认：测试未发现任何 DNS 服务器\n", "Cannot confirm: the test found no DNS server\n") + local); return; }
            string cc = x.Overseas.Country;
            // Warn only when none of them is in the exit's country: public DNS such as Google's is
            // anycast and answers from several countries at once (JP and US for a Tokyo server).
            bool elsewhere = cc.Length > 0 && d.Servers.Any(v => v.Country.Length > 0) && !d.Servers.Any(v => v.Country == cc);
            _dnsLine.Set(d.FakeIp != true || elsewhere ? Mark.Warn : Mark.Ok,
                (elsewhere ? L.T("无泄漏，但 DNS 服务器与出口不在同一国家", "No leak, but the DNS servers are not in the exit's country") : L.T("无泄漏：网站域名在出口一侧解析", "No leak: site names are resolved on the exit's side")) +
                L.T("\n解析服务器：", "\nResolvers: ") + who + "\n" + local);
        }

        /// <summary>
        /// WebRTC: what overseas STUN servers saw (WebRTC and QUIC go this way): nothing (refused,
        /// the residential is TCP only), the residential exit, or the real IP; then each browser's
        /// setting (Chrome and Edge policies, Firefox user.js), for the browsers on this PC.
        /// </summary>
        void SetWebRtcRow(ExitState x, LocalState l, bool busy)
        {
            var lines = new List<string>();
            bool policyOk = true;
            if (l != null)
            {
                if (l.ChromeInstalled || l.ChromeWebRtc != null)
                {
                    bool ok = l.ChromeWebRtc == Browsers.Wanted;
                    policyOk &= ok;
                    lines.Add(L.T("Chrome：", "Chrome: ") + (ok ? L.T("WebRTC 只经代理", "WebRTC through the proxy only") : l.ChromeWebRtc == null ? L.T("WebRTC 未限制", "WebRTC not limited") : L.T("WebRTC 策略为 ", "WebRTC policy is ") + l.ChromeWebRtc));
                }
                if (l.EdgeInstalled || l.EdgeWebRtc != null)
                {
                    bool ok = l.EdgeWebRtc == Browsers.Wanted;
                    policyOk &= ok;
                    lines.Add(L.T("Edge：", "Edge: ") + (ok ? L.T("WebRTC 只经代理", "WebRTC through the proxy only") : l.EdgeWebRtc == null ? L.T("WebRTC 未限制", "WebRTC not limited") : L.T("WebRTC 策略为 ", "WebRTC policy is ") + l.EdgeWebRtc));
                }
                if (l.FirefoxProfiles > 0)
                {
                    bool ok = l.FirefoxRelayOnly == l.FirefoxProfiles;
                    policyOk &= ok;
                    lines.Add(L.T("Firefox：", "Firefox: ") + (ok ? L.T("WebRTC 只经中继服务器", "WebRTC through relay servers only") :
                        l.FirefoxRelayOnly == 0 ? L.T("WebRTC 未限制", "WebRTC not limited") : L.T("已限制 " + l.FirefoxRelayOnly + "/" + l.FirefoxProfiles + " 个配置文件", "limited in " + l.FirefoxRelayOnly + "/" + l.FirefoxProfiles + " profiles")));
                }
                if (!policyOk) lines.Add(l.Deployed ? L.T("关闭再开启断网保护即可补上浏览器设置", "Turn protection off and on again to put the browser settings in place") : L.T("浏览器设置将在部署时完成", "The browser settings are made at install time"));
            }
            string tail = lines.Count > 0 ? "\n" + string.Join("\n", lines) : "";
            bool warnPolicy = !policyOk && l != null && l.Deployed;
            if (x == null || x.Udp == null) { _rtcLine.Set(Mark.Wait, (busy ? L.T("检查中…", "Checking…") : L.T("每 5 分钟检查一次", "Checked every 5 minutes")) + tail); return; }
            StunReply leak = Probe.UdpLeak(x);
            if (leak != null)
            {
                int i = leak.Server.LastIndexOf(':');
                _rtcLine.Set(Mark.Fail, L.T("泄漏：", "Leak: ") + (i > 0 ? leak.Server.Substring(0, i) : leak.Server) + L.T(" 看到了 ", " saw ") + M(leak.Mapped) + tail);
                return;
            }
            StunReply via = Array.Find(x.Udp.Overseas, o => o.Ok);
            if (via != null)
                _rtcLine.Set(warnPolicy ? Mark.Warn : Mark.Ok, L.T("无泄漏：海外 UDP 经住宅出口\n海外 STUN 服务器看到的是住宅出口（", "No leak: overseas UDP goes through the residential exit\nOverseas STUN servers see the residential exit (") + M(via.Mapped) + L.T("）", ")") + tail);
            else if (Array.Exists(x.Udp.Domestic, d => d.Ok))
                _rtcLine.Set(warnPolicy ? Mark.Warn : Mark.Ok, L.T("无泄漏：海外 UDP 已被拦截\n海外 STUN 无响应，浏览器会改用 TCP", "No leak: overseas UDP is blocked\nOverseas STUN does not answer, so browsers fall back to TCP") + tail);
            else _rtcLine.Set(Mark.Warn, L.T("无法确认：国内 STUN 服务器也无响应", "Cannot confirm: the domestic STUN server does not answer either") + tail);
        }

        // ------------------------------------------------------------ 直连程序

        /// <summary>The programs set to go direct, each with 移除; rebuilt only when something it shows changed.</summary>
        void DrawDirect(LocalState l)
        {
            List<string> apps = l == null ? new List<string>() : l.DirectApps;
            bool deployed = l != null && l.Deployed;
            bool on = deployed && !l.OffFlag && l.KillSwitchOn;
            int filters = l != null && l.Wfp != null && l.Wfp.Known ? l.Wfp.DirectFilters : -1;
            bool busy = RunBusy("direct");
            bool can = deployed && Paths.ScriptsDir != null && !busy;
            _directAdd.Enabled = can;
            string key = string.Join("|", apps) + "#" + deployed + on + filters + busy + (Paths.ScriptsDir != null) + (l == null);
            if (key == _directShown) return;
            _directShown = key;

            _directList.SuspendLayout();
            foreach (Control c in _directList.Controls.Cast<Control>().ToArray()) c.Dispose();
            _directList.Controls.Clear();
            int w = _directCard.ContentWidth;
            if (l == null) _directList.Controls.Add(Line(w, Mark.Wait, L.T("检查中…", "Checking…")));
            else if (!deployed) _directList.Controls.Add(Line(w, Mark.None, L.T("完成部署后即可添加。", "You can add programs once setup is done.")));
            else if (apps.Count == 0) _directList.Controls.Add(Line(w, Mark.None, L.T("尚未添加任何程序。", "No programs added yet.")));
            else
            {
                for (int i = 0; i < apps.Count; i++)
                {
                    if (i > 0) _directList.Controls.Add(new Panel { Width = w, Height = 1, BackColor = Theme.Border, Margin = Ui.Pad(0, 6, 0, 6) });
                    _directList.Controls.Add(DirectRow(apps[i], w, can));
                }
                // The list is saved but the filters do not let these programs out (yet).
                if (on && l.Wfp != null && l.Wfp.On && filters == 0 && apps.Any(DirectApps.Exists))
                {
                    StatusLine warn = Line(w, Mark.Warn, L.T("过滤规则中还没有这些程序的放行规则\n自愈任务通常会在 1 分钟内补上；如果一直如此，请关闭再开启断网保护。", "The filters do not let these programs through yet\nThe watchdog usually adds them within a minute; if it stays like this, turn protection off and on again."));
                    warn.Margin = Ui.Pad(0, 12, 0, 0);
                    _directList.Controls.Add(warn);
                }
                else if (deployed && !on)
                {
                    StatusLine note = Line(w, Mark.None, L.T("断网保护已关闭，目前所有程序都可以直接联网。重新开启后，列表中的程序仍保持直连。", "Protection is off, so every program can go online directly now. Once it is back on, the programs on the list still go direct."));
                    note.Margin = Ui.Pad(0, 12, 0, 0);
                    _directList.Controls.Add(note);
                }
            }
            _directList.ResumeLayout(true);
        }

        /// <summary>One program: its icon, its name and path, and 移除.</summary>
        Control DirectRow(string path, int w, bool can)
        {
            bool exists = DirectApps.Exists(path);
            var row = new Panel { Width = w, Margin = Ui.Pad(0, 2, 0, 2) };
            int icon = Ui.Px(28);
            var pic = new PictureBox { Size = new Size(icon, icon), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent };
            if (File.Exists(path))
            {
                try
                {
                    using (Icon ic = Icon.ExtractAssociatedIcon(path))
                        if (ic != null) pic.Image = new Bitmap(ic.ToBitmap(), icon, icon);
                }
                catch { }
            }
            if (pic.Image == null) pic.Image = Theme.GlyphBitmap(Theme.GlyphOpen, Theme.Muted, icon);
            pic.Disposed += (s, e) => { if (pic.Image != null) pic.Image.Dispose(); };
            var remove = new FlatButton(L.T("移除", "Remove"), ButtonKind.Ghost, Theme.GlyphDelete) { Margin = Padding.Empty, Enabled = can };
            remove.Click += (s, e) => RemoveDirectApp(path);
            // Gone (an update moved it): point the entry at the new file in one step.
            FlatButton reselect = null;
            if (!exists)
            {
                reselect = new FlatButton(L.T("重新选择…", "Choose again…"), ButtonKind.Secondary, Theme.GlyphFolder) { Margin = Padding.Empty, Enabled = can };
                reselect.Click += (s, e) => ReselectDirectApp(path);
            }
            int buttons = remove.Width + (reselect != null ? reselect.Width + Ui.Px(8) : 0);
            int tx = icon + Ui.Px(12), tw = w - tx - buttons - Ui.Px(12);
            var name = new Label
            {
                Text = exists ? DirectApps.Name(path) : Path.GetFileName(path), AutoSize = false, AutoEllipsis = true, UseMnemonic = false,
                Font = Theme.Body, ForeColor = Theme.Text, BackColor = Color.Transparent,
                Width = tw, Height = TextRenderer.MeasureText("中", Theme.Body).Height, Location = new Point(tx, 0),
            };
            var where = new Label
            {
                Text = exists ? path : L.T("文件不存在，未放行", "The file is gone, so it is not let through"), AutoSize = false, AutoEllipsis = true, UseMnemonic = false,
                Font = Theme.Small, ForeColor = exists ? Theme.Muted : Theme.WarnText, BackColor = Color.Transparent,
                Width = tw, Height = TextRenderer.MeasureText("中", Theme.Small).Height, Location = new Point(tx, name.Bottom + Ui.Px(2)),
            };
            _pageTips.SetToolTip(where, path);
            row.Height = Math.Max(Math.Max(where.Bottom, icon), remove.Height) + Ui.Px(2);
            pic.Location = new Point(0, (row.Height - icon) / 2);
            row.Height = Math.Max(row.Height, (reselect != null ? reselect.Height : 0) + Ui.Px(2));
            remove.Location = new Point(w - remove.Width, (row.Height - remove.Height) / 2);
            row.Controls.Add(pic);
            row.Controls.Add(name);
            row.Controls.Add(where);
            row.Controls.Add(remove);
            if (reselect != null)
            {
                reselect.Location = new Point(remove.Left - Ui.Px(8) - reselect.Width, (row.Height - reselect.Height) / 2);
                row.Controls.Add(reselect);
            }
            return row;
        }

        /// <summary>A direct program whose file is gone: pick where it is now, and put that in its place.</summary>
        void ReselectDirectApp(string oldPath)
        {
            if (_app == null || _l == null) return;
            string path;
            using (var d = new OpenFileDialog
            {
                Title = L.T("「", "\"") + Path.GetFileName(oldPath) + L.T("」现在在哪里？", "\" has moved. Where is it now?"), Filter = L.T("程序 (*.exe)|*.exe", "Programs (*.exe)|*.exe"), CheckFileExists = true, DereferenceLinks = true,
                FileName = Path.GetFileName(oldPath),
            })
            {
                // Start where it used to be, or as close to that as still exists.
                string near = Path.GetDirectoryName(oldPath);
                while (!string.IsNullOrEmpty(near) && !Directory.Exists(near)) near = Path.GetDirectoryName(near);
                if (!string.IsNullOrEmpty(near)) d.InitialDirectory = near;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                path = Path.GetFullPath(d.FileName);
            }
            string why = DirectApps.Refuse(path);
            if (why != null)
            {
                Dialog.Show(this, why, L.T("ClashGuard · 无法添加这个程序", "ClashGuard · Cannot add this program"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            List<string> list = _l.DirectApps
                .Select(p => string.Equals(p, oldPath, StringComparison.OrdinalIgnoreCase) ? path : p)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            DialogResult r = Dialog.Show(this,
                L.T("「", "\"") + DirectApps.Name(path) + L.T("」\n", "\"\n") + path + "\n\n" +
                L.T("将用它替换已找不到的 ", "It replaces the missing ") + oldPath + L.T("。\n设为直连后，这个程序不再受断网保护限制：它绕过代理联网时，或代理断开时，对方看到的是你的真实 IP。\n\n", ".\nOnce direct, the program is no longer held by protection: when it goes around the proxy, or the proxy drops, the other side sees your real IP.\n\n") +
                L.T("接下来会弹出管理员确认（UAC）。", "Windows asks for administrator approval (UAC) next."),
                L.T("ClashGuard · 更换直连程序的位置？", "ClashGuard · Change the direct program's location?"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, L.T("更换", "Change"), L.T("取消", "Cancel"));
            if (r != DialogResult.Yes) return;
            _app.SetDirectApps(this, list);
        }

        void AddDirectApp()
        {
            if (_app == null || _l == null) return;
            string path;
            using (var d = new OpenFileDialog { Title = L.T("选择要设为直连的程序", "Pick the program to go direct"), Filter = L.T("程序 (*.exe)|*.exe", "Programs (*.exe)|*.exe"), CheckFileExists = true, DereferenceLinks = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                path = Path.GetFullPath(d.FileName);
            }
            string why = DirectApps.Refuse(path);
            if (why != null)
            {
                Dialog.Show(this, why, L.T("ClashGuard · 无法添加这个程序", "ClashGuard · Cannot add this program"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var list = new List<string>(_l.DirectApps);
            string name = DirectApps.Name(path);
            if (list.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                Dialog.Show(this, L.T("「", "\"") + name + L.T("」已在直连程序列表中。", "\" is already on the direct program list."), "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            DialogResult r = Dialog.Show(this,
                L.T("「", "\"") + name + L.T("」\n", "\"\n") + path + "\n\n" +
                L.T("设为直连后，这个程序不再受断网保护限制：它绕过代理联网时，或代理断开时，对方看到的是你的真实 IP。", "Once direct, the program is no longer held by protection: when it goes around the proxy, or the proxy drops, the other side sees your real IP. ") +
                L.T("请只添加确实需要直连、且可以接受暴露真实 IP 的程序。\n\n", "Add only programs that really need to go direct and may show your real IP.\n\n") +
                L.T("放行按程序路径匹配；接下来会弹出管理员确认（UAC）。", "It is let through by its path. Windows asks for administrator approval (UAC) next."),
                L.T("ClashGuard · 添加直连程序？", "ClashGuard · Add a direct program?"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2, L.T("添加", "Add"), L.T("取消", "Cancel"));
            if (r != DialogResult.Yes) return;
            list.Add(path);
            _app.SetDirectApps(this, list);
        }

        void RemoveDirectApp(string path)
        {
            if (_app == null || _l == null) return;
            string name = DirectApps.Exists(path) ? DirectApps.Name(path) : Path.GetFileName(path);
            DialogResult r = Dialog.Show(this,
                L.T("将「", "Once \"") + name + L.T("」移出直连程序后，它会重新受断网保护限制：只能经代理联网，代理断开时无法联网。\n\n接下来会弹出管理员确认（UAC）。", "\" is off the direct list, protection holds it again: it can only go online through the proxy, and not at all when the proxy drops.\n\nWindows asks for administrator approval (UAC) next."),
                L.T("ClashGuard · 移除直连程序？", "ClashGuard · Remove the direct program?"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1, L.T("移除", "Remove"), L.T("取消", "Cancel"));
            if (r != DialogResult.Yes) return;
            _app.SetDirectApps(this, _l.DirectApps.Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)).ToList());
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
            if (l.OffFlag) { mark = Mark.Wait; return L.T("已暂停（保护已关闭）", "Paused (protection is off)"); }
            if (l.Paused) { mark = Mark.Wait; return L.T("等待恢复（" + l.PauseUntil.Value.ToString("HH:mm") + "）", "Waiting to resume (" + l.PauseUntil.Value.ToString("HH:mm") + ")"); }
            if (!l.WatchdogLast.HasValue) { mark = Mark.Warn; return L.T("无运行记录", "No runs recorded"); }
            TimeSpan ago = DateTime.Now - l.WatchdogLast.Value;
            int sec = (int)Math.Max(0, ago.TotalSeconds), min = (int)ago.TotalMinutes;
            string when = ago.TotalSeconds < 90 ? L.T(sec + " 秒前", sec + " s ago") :
                          ago.TotalMinutes < 120 ? L.T(min + " 分钟前", min + " min ago") :
                          l.WatchdogLast.Value.ToString("MM-dd HH:mm");
            if (l.WatchdogFailed) { mark = Mark.Fail; return L.T("上次运行出错（", "Last run failed (") + when + L.T("）", ")"); }
            if (Probe.WatchdogStale(l)) { mark = Mark.Warn; return L.T("超过 " + Probe.WatchdogStaleMinutes + " 分钟未运行（" + when + "）", "Not run for over " + Probe.WatchdogStaleMinutes + " min (" + when + ")"); }
            return L.T("正常（", "OK (") + when + L.T("）", ")");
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
        /// <summary>The badge to show: IPSuper's own word, or its English for an English UI.</summary>
        public string BadgeText
        {
            get
            {
                if (!L.English) return Badge;
                switch (Mark)
                {
                    case Mark.Fail: return "risky";
                    case Mark.Warn: return "fair";
                    case Mark.Ok: return "safe";
                    default: return Badge;
                }
            }
        }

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
