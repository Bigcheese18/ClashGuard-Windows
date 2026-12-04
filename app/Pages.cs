using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Timer = System.Windows.Forms.Timer;

namespace ClashGuard
{
    // The pages the side bar switches between, right of it in the main window: a web
    // page (WebView2), one of the tool windows set inside the main window, and a plain
    // scrolling page built from cards.

    /// <summary>A site the main window can show: where it is and what it tells you.</summary>
    sealed class WebSite
    {
        public string Key, Name, Host, Url, Blurb;
        public char Glyph;
        public Color Tint = Theme.Accent;
        /// <summary>Optional script, run in the page, returning what it shows as a JSON string (see WebPage.Probed).</summary>
        public string Probe;
        /// <summary>Requests the page must not make (URL patterns, * as wildcard): answered with an empty 204.</summary>
        public string[] Block = new string[0];
        /// <summary>Page zoom (1 = 100%); a little smaller fits a desktop layout into the page area.</summary>
        public double Zoom = 0.9;
    }

    /// <summary>
    /// A web page inside the main window: a header (site, what it is for, reload, open in
    /// the browser) over a WebView2. The page goes out through Clash like everything else,
    /// so it sees the same exit. Unload frees the browser while the window is hidden.
    /// </summary>
    sealed class WebPage : Panel
    {
        public readonly WebSite Info;
        readonly Panel _bar, _body;
        readonly BusyBar _busy;
        readonly Label _title, _sub;
        readonly FlatButton _reload, _browser;
        readonly FlowLayoutPanel _error;
        readonly Callout _errorText;
        WebView2 _web;
        int _gen;            // bumped by Unload, so a late initialisation knows it is stale
        readonly Timer _probe = new Timer { Interval = 2000 };
        bool _probing;
        string _probed;

        /// <summary>Raised on the UI thread with what <see cref="WebSite.Probe"/> returned, each time it changes.</summary>
        public event Action<WebPage, string> Probed;

        /// <summary>Where to open the site this time (null or empty: <see cref="WebSite.Url"/>).</summary>
        public Func<string> StartUrl;

        string Start
        {
            get
            {
                string u = StartUrl == null ? null : StartUrl();
                return string.IsNullOrEmpty(u) ? Info.Url : u;
            }
        }

        static Task<CoreWebView2Environment> _env;

        /// <summary>The browser profile (cookies, cache) of every page; previews use a scratch folder.</summary>
        public static string DataFolder = Path.Combine(Paths.DataDir, "WebView2");

        public WebPage(WebSite site)
        {
            Info = site;
            BackColor = Theme.Bg;

            _bar = new Panel { Dock = DockStyle.Top, Height = Ui.Px(68), BackColor = Theme.Rail };
            _bar.Paint += (s, e) =>
            {
                var ib = new Rectangle(Ui.Px(24), (_bar.Height - Ui.Px(36)) / 2, Ui.Px(36), Ui.Px(36));
                Theme.FillRound(e.Graphics, ib, Ui.Px(8), Theme.Tint(Info.Tint, 0.82f));
                using (Font f = Theme.IconFont(13f)) Theme.DrawGlyph(e.Graphics, Info.Glyph, f, Info.Tint, ib);
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, _bar.Height - 1, _bar.Width, _bar.Height - 1);
            };
            _title = new Label { Text = site.Name, AutoSize = true, Font = Theme.H2, ForeColor = Theme.Text, BackColor = Color.Transparent, UseMnemonic = false };
            _sub = new Label { Text = site.Blurb, AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Color.Transparent, UseMnemonic = false, AutoEllipsis = true };
            _reload = new FlatButton(L.T("重新检测", "Check again"), ButtonKind.Secondary, Theme.GlyphRefresh) { Margin = Padding.Empty };
            _reload.Click += (s, e) => Reload();
            _browser = new FlatButton(L.T("在浏览器打开", "Open in browser"), ButtonKind.Ghost, Theme.GlyphOpen) { Margin = Padding.Empty };
            _browser.Click += (s, e) => Shell.Open(_web != null && _web.CoreWebView2 != null ? _web.CoreWebView2.Source : Info.Url);
            _bar.Controls.Add(_title);
            _bar.Controls.Add(_sub);
            _bar.Controls.Add(_reload);
            _bar.Controls.Add(_browser);
            _bar.Resize += (s, e) => LayoutBar();

            _busy = new BusyBar { Dock = DockStyle.Top, Height = Ui.Px(2) };
            _busy.Stop(Theme.Rail);
            _body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };

            // shown instead of the page when WebView2 cannot start
            _error = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Visible = false, BackColor = Theme.Bg };
            _errorText = new Callout(Ui.Px(520));
            var errorRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Padding.Empty };
            var retry = new FlatButton(L.T("重试", "Retry"), ButtonKind.Primary, Theme.GlyphRefresh);
            retry.Click += (s, e) => { Unload(); Load(); };
            var open = new FlatButton(L.T("在浏览器打开", "Open in browser"), ButtonKind.Secondary, Theme.GlyphOpen);
            open.Click += (s, e) => Shell.Open(Start);
            errorRow.Controls.Add(retry);
            errorRow.Controls.Add(open);
            _error.Controls.Add(_errorText);
            _error.Controls.Add(errorRow);
            _body.Controls.Add(_error);
            _body.Resize += (s, e) => PlaceError();

            Controls.Add(_body);
            Controls.Add(_busy);
            Controls.Add(_bar);
            _probe.Tick += (s, e) => ProbeOnce();
            LayoutBar();
        }

        void LayoutBar()
        {
            int x = Ui.Px(24) + Ui.Px(36) + Ui.Px(14);
            int right = _bar.Width - Ui.Px(20);
            _browser.Location = new Point(right - _browser.Width, (_bar.Height - _browser.Height) / 2);
            _reload.Location = new Point(_browser.Left - Ui.Px(6) - _reload.Width, _browser.Top);
            int th = _title.PreferredHeight, sh = _sub.PreferredHeight;
            int y = (_bar.Height - th - sh - Ui.Px(2)) / 2;
            _title.Location = new Point(x, y);
            _sub.AutoSize = false;
            _sub.Size = new Size(Math.Max(Ui.Px(40), _reload.Left - Ui.Px(16) - x), sh);
            _sub.Location = new Point(x, _title.Bottom + Ui.Px(2));
        }

        void PlaceError()
        {
            _error.Location = new Point(Math.Max(Ui.Px(24), (_body.Width - _error.Width) / 2), Ui.Px(48));
        }

        public bool Loaded { get { return _web != null; } }

        /// <summary>Creates the browser and opens the site, once; later calls do nothing.</summary>
        public void Load()
        {
            if (_web != null) return;
            _error.Visible = false;
            _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Theme.Bg };
            _body.Controls.Add(_web);
            _busy.Start();
            Init(_web, _gen);
        }

        /// <summary>
        /// Every page's WebRTC gathers relay (TURN) candidates only: no host or STUN ones. The
        /// rules send UDP to a STUN server in China DIRECT, so it would see the real IP, and
        /// IPPure's leak check asks exactly such servers (and stun.voip.blackberry.com, abroad but
        /// in geosite:cn). Chrome is kept from it by the WebRtcIPHandling policy (docs/manual.md
        /// step 1); WebView2 reads neither that policy nor
        /// --force-webrtc-ip-handling-policy (the browser process gets it, renderers do not), so
        /// the page's own RTCPeerConnection is wrapped instead.
        /// </summary>
        const string RelayOnlyWebRtc = @"(() => {
  const Native = window.RTCPeerConnection;
  if (!Native) return;
  const relay = c => Object.assign({}, c, { iceTransportPolicy: 'relay' });
  class PC extends Native { constructor(c, ...rest) { super(relay(c), ...rest); } }
  const set = Native.prototype.setConfiguration;
  if (set) Native.prototype.setConfiguration = function (c) { return set.call(this, relay(c)); };
  window.RTCPeerConnection = PC;
  if (window.webkitRTCPeerConnection) window.webkitRTCPeerConnection = PC;
})();";

        static Task<CoreWebView2Environment> Environment()
        {
            if (_env == null || _env.IsFaulted || _env.IsCanceled)
                _env = CoreWebView2Environment.CreateAsync(null, DataFolder);
            return _env;
        }

        async void Init(WebView2 web, int gen)
        {
            try
            {
                CoreWebView2Environment env = await Environment();
                if (gen != _gen || web.IsDisposed) return;
                await web.EnsureCoreWebView2Async(env);
                if (gen != _gen || web.IsDisposed || web.CoreWebView2 == null) return;
                // Before the first navigation: no page runs without it.
                await web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(RelayOnlyWebRtc);
            }
            catch (Exception e)
            {
                if (gen != _gen) return;
                App.Log("webview2 " + Info.Key + ": " + e.GetType().Name + " " + e.Message);
                bool missing = e is WebView2RuntimeNotFoundException;
                Fail(missing
                    ? L.T("没有找到 WebView2（Edge 浏览器内核），所以没法在这里打开 ", "WebView2 (the Microsoft Edge engine) was not found, so ") + Info.Name + L.T("。\n安装或更新 Microsoft Edge 后再试，或者先在浏览器里打开。", " cannot open here.\nInstall or update Microsoft Edge and try again, or open it in your browser.")
                    : L.T("打开 ", "Could not open ") + Info.Name + L.T(" 失败：", ": ") + e.Message);
                return;
            }
            if (gen != _gen || web.IsDisposed || web.CoreWebView2 == null) return;
            CoreWebView2 core = web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = true;
            // A link that wants a new window goes to the browser: no extra windows from here.
            core.NewWindowRequested += (s, e) => { e.Handled = true; Shell.Open(e.Uri); };
            if (Info.Block.Length > 0)
            {
                foreach (string pattern in Info.Block) core.AddWebResourceRequestedFilter(pattern, CoreWebView2WebResourceContext.All);
                CoreWebView2Environment env = web.CoreWebView2.Environment;
                core.WebResourceRequested += (s, e) =>
                {
                    e.Response = env.CreateWebResourceResponse(null, 204, "No Content", "");
                };
            }
            core.NavigationStarting += (s, e) => { if (gen == _gen) _busy.Start(); };
            core.NavigationCompleted += (s, e) =>
            {
                if (gen != _gen) return;
                _busy.Stop(Theme.Rail);
                if (e.IsSuccess && Info.Probe != null) _probe.Start();
            };
            core.ProcessFailed += (s, e) =>
            {
                if (gen != _gen) return;
                App.Log("webview2 " + Info.Key + " process failed: " + e.ProcessFailedKind);
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                    BeginInvoke(new Action(() => { Unload(); Fail(Info.Name + L.T(" 的页面意外关闭了。点「重试」重新打开。", "'s page closed unexpectedly. Click Retry to open it again.")); }));
            };
            if (Info.Zoom > 0) web.ZoomFactor = Info.Zoom;
            core.Navigate(Start);
        }

        void Fail(string text)
        {
            _busy.Stop(Theme.Rail);
            if (_web != null) { _body.Controls.Remove(_web); _web.Dispose(); _web = null; }
            _gen++;
            _errorText.Set(Mark.Warn, text);
            _error.Visible = true;
            PlaceError();
        }

        public void Reload()
        {
            if (_web == null) { _error.Visible = false; Load(); return; }
            if (_web.CoreWebView2 == null) return;
            // Back to the site's own page: a reload of the first page checks the exit again.
            _web.CoreWebView2.Navigate(Start);
        }

        /// <summary>Frees the browser (its processes take a lot of memory); Load starts it again.</summary>
        public void Unload()
        {
            _gen++;
            _probe.Stop();
            _busy.Stop(Theme.Rail);
            if (_web == null) return;
            WebView2 web = _web;
            _web = null;
            _body.Controls.Remove(web);
            try { web.Dispose(); } catch (Exception e) { App.Log("webview2 dispose: " + e.Message); }
        }

        // ------------------------------------------------------------ reading the result

        /// <summary>
        /// Reads what the page shows every couple of seconds while it is open: a result comes
        /// when the user asks the site for one, and its sources fill in one by one.
        /// </summary>
        async void ProbeOnce()
        {
            if (_web == null || _web.CoreWebView2 == null) { _probe.Stop(); return; }
            if (_probing || !Visible || !_web.Visible) return;
            int gen = _gen;
            string json;
            _probing = true;
            try { json = await _web.CoreWebView2.ExecuteScriptAsync(Info.Probe); }
            catch (Exception e) { App.Log("probe " + Info.Key + ": " + e.Message); _probe.Stop(); return; }
            finally { _probing = false; }
            if (gen != _gen || string.IsNullOrEmpty(json) || json == "null") return;
            string text;
            try { text = new JavaScriptSerializer().Deserialize<string>(json); }
            catch { return; }
            if (string.IsNullOrEmpty(text) || text == _probed) return;
            _probed = text;
            if (Probed != null) Probed(this, text);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Unload();
                _probe.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// One of the tool windows (管理节点, 部署向导, a script run) set inside the main window:
    /// no frame of its own, filling the page. Smaller than the window was designed for, the
    /// page scrolls instead of squeezing it.
    /// </summary>
    sealed class FormHost : Panel
    {
        public readonly Form Form;
        readonly Size _min;

        public FormHost(Form f)
        {
            Form = f;
            BackColor = Theme.Bg;
            AutoScroll = true;
            Theme.DarkScroll(this);
            Size border = f.Size - f.ClientSize;
            _min = new Size(Math.Max(0, f.MinimumSize.Width - border.Width), Math.Max(0, f.MinimumSize.Height - border.Height));
            f.TopLevel = false;
            f.FormBorderStyle = FormBorderStyle.None;
            f.ShowInTaskbar = false;
            f.MinimumSize = Size.Empty;
            f.MaximumSize = Size.Empty;
            f.StartPosition = FormStartPosition.Manual;
            f.Location = Point.Empty;
            Controls.Add(f);
            Fit();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Fit();
        }

        void Fit()
        {
            if (Form == null || Form.IsDisposed) return;
            Form.Size = new Size(Math.Max(ClientSize.Width, _min.Width), Math.Max(ClientSize.Height, _min.Height));
        }
    }

    /// <summary>
    /// A plain page: a title, a gray line under it, then cards, in a centered column that
    /// scrolls. <see cref="Fill"/> builds the cards for a width; the page is built again
    /// when that width changes (the window was resized) or when asked to (state changed).
    /// </summary>
    sealed class CardPage : ScrollPanel
    {
        public readonly string Title, Subtitle;
        public Action<FlowLayoutPanel, int> Fill;
        FlowLayoutPanel _col;
        int _w = -1;

        public CardPage(string title, string subtitle)
        {
            Title = title;
            Subtitle = subtitle;
            BackColor = Theme.Bg;
            AutoScrollMargin = new Size(0, Ui.Px(24));
        }

        static int Pad { get { return Ui.Px(24); } }

        int WidthNow
        {
            get
            {
                int avail = ClientSize.Width - Pad * 2 - (VScroll ? 0 : SystemInformation.VerticalScrollBarWidth);
                int w = Math.Max(Ui.Px(360), Math.Min(avail, Ui.Px(760)));
                return w - w % Ui.Px(8);
            }
        }

        /// <summary>Builds the page again (the state it shows changed).</summary>
        public void Rebuild()
        {
            _w = -1;
            Relayout();
        }

        /// <summary>Scrolls to the bottom (where a result just added is).</summary>
        public void ScrollToEnd()
        {
            if (_col == null) return;
            AutoScrollPosition = new Point(0, _col.Height);
            Center();
            Invalidate(true);
        }

        /// <summary>Builds the page for the current width if that changed, then centers it.</summary>
        public void Relayout()
        {
            if (Fill == null || ClientSize.Width <= 0) return;
            int w = WidthNow;
            if (w != _w)
            {
                _w = w;
                SuspendLayout();
                foreach (Control c in Controls.Cast<Control>().ToArray()) c.Dispose();
                Controls.Clear();
                AutoScrollPosition = Point.Empty;
                _col = new FlowLayoutPanel
                {
                    AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
                    WrapContents = false, Margin = Padding.Empty,
                };
                bool sub = !string.IsNullOrEmpty(Subtitle);
                _col.Controls.Add(new Label { Text = Title, AutoSize = true, Font = Theme.Title, ForeColor = Theme.Text, Margin = Ui.Pad(0, 0, 0, sub ? 4 : 16), UseMnemonic = false });
                if (sub) _col.Controls.Add(Ui.Text(Subtitle, w, Theme.Muted, Ui.Pad(0, 0, 0, 16)));
                Fill(_col, w);
                Controls.Add(_col);
                ResumeLayout(true);
            }
            Center();
        }

        void Center()
        {
            if (_col == null) return;
            int avail = ClientSize.Width - Pad * 2;
            Point o = AutoScrollPosition;
            _col.Location = new Point(o.X + Pad + Math.Max(0, (avail - _w) / 2), o.Y + Pad);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Center(); // built again for the new width once the resize pauses (the main window calls Relayout)
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) Relayout();
        }
    }
}
