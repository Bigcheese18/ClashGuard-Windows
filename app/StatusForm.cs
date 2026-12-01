using System;
using System.Drawing;
using System.Windows.Forms;

namespace ClashGuard
{
    /// <summary>
    /// The main panel (tray icon click). Top to bottom: the verdict, the protection
    /// switch, exit IPs, what keeps protection running, and every feature as a labelled
    /// tile, so nothing hides in the right-click menu.
    /// </summary>
    sealed class StatusForm : Form
    {
        readonly TrayApp _app;
        readonly ScrollPanel _scroll;
        readonly FlowLayoutPanel _root;
        readonly FlowLayoutPanel _banner, _notice;
        readonly Callout _noticeText;
        readonly Card _hero;
        readonly PictureBox _icon;
        readonly Label _headline, _advice;
        readonly Panel _protRow;
        readonly Label _protTitle, _protText;
        readonly ToggleSwitch _toggle;
        readonly FlatButton _deploy;
        readonly StatusLine _overseas, _domestic;
        readonly StatusLine[] _states;
        readonly Label _checked;
        readonly FlatButton _refresh;
        readonly ActionTile _tileAcceptance;

        static readonly string[] StateRows = { "虚拟网卡（TUN）", "Clash Verge 服务", "自愈任务" };

        public StatusForm(TrayApp app)
        {
            _app = app;
            Text = "ClashGuard";
            Theme.Window(this);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.Manual;

            // The content sizes itself; the window fits it, and scrolls when the screen is
            // shorter (1080p at 150% has about 690 px of height to give).
            int w = Ui.Px(440);
            _scroll = new ScrollPanel { Dock = DockStyle.Fill, AutoScrollMargin = new Size(0, Ui.Px(10)) };
            var root = _root = new FlowLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Margin = Padding.Empty, Location = new Point(Ui.Px(14), Ui.Px(14)),
            };

            // Shown only when antivirus is boxing the exe in (see TrayApp.Restricted).
            _banner = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty, Visible = false };
            var bannerText = new Callout(w);
            bannerText.Set(Mark.Warn, TrayApp.RestrictedText);
            bannerText.Margin = Ui.Pad(0, 0, 0, 4);
            var bannerLink = new FlatButton("打开 ClashGuard 所在文件夹", ButtonKind.Ghost, Theme.GlyphFolder) { Margin = Ui.Pad(0, 0, 0, 8) };
            bannerLink.Click += (s, e) => Shell.Open(Paths.ExeDir);
            _banner.Controls.Add(bannerText);
            _banner.Controls.Add(bannerLink);
            root.Controls.Add(_banner);

            // Shown when the overseas exit IP changed without a switch in 管理节点, until dismissed.
            _notice = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty, Visible = false };
            _noticeText = new Callout(w) { Margin = Ui.Pad(0, 0, 0, 4) };
            var noticeRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Ui.Pad(0, 0, 0, 8) };
            var noticeOk = new FlatButton("知道了", ButtonKind.Ghost, Theme.GlyphCheck) { Margin = Ui.Pad(0, 0, 4, 0) };
            noticeOk.Click += (s, e) => { if (_app != null) _app.DismissExitNotice(); };
            var noticeNodes = new FlatButton("打开管理节点", ButtonKind.Ghost, Theme.GlyphSwitch) { Margin = Padding.Empty };
            noticeNodes.Click += (s, e) => { if (_app != null) _app.ShowNodes(); };
            noticeRow.Controls.Add(noticeOk);
            noticeRow.Controls.Add(noticeNodes);
            _notice.Controls.Add(_noticeText);
            _notice.Controls.Add(noticeRow);
            root.Controls.Add(_notice);

            // 1. the verdict: shield, headline, what to do
            _hero = new Card { Width = w, Padding = Ui.Pad(16, 16, 16, 16) };
            _icon = new PictureBox { Size = Ui.Size(48, 48), SizeMode = PictureBoxSizeMode.Zoom, Location = new Point(Ui.Px(16), Ui.Px(16)), BackColor = Color.Transparent };
            int tx = Ui.Px(16 + 48 + 14), tw = w - tx - Ui.Px(16);
            _headline = new Label { AutoSize = true, Font = Theme.Title, Location = new Point(tx, Ui.Px(14)), MaximumSize = new Size(tw, 0), BackColor = Color.Transparent };
            _advice = new Label { AutoSize = true, ForeColor = Theme.Muted, MaximumSize = new Size(tw, 0), BackColor = Color.Transparent, UseMnemonic = false };
            _hero.Controls.Add(_icon);
            _hero.Controls.Add(_headline);
            _hero.Controls.Add(_advice);
            root.Controls.Add(_hero);

            // 2. the protection switch
            var prot = new Section(w);
            _protRow = new Panel { Width = prot.ContentWidth, Margin = Padding.Empty };
            _protTitle = new Label { Text = "断网保护", AutoSize = true, Font = Theme.H2, Location = new Point(0, 0) };
            _protText = new Label { AutoSize = true, ForeColor = Theme.Muted, MaximumSize = new Size(prot.ContentWidth - Ui.Px(120), 0), UseMnemonic = false };
            _toggle = new ToggleSwitch();
            _toggle.Click += (s, e) => _app.ToggleProtection(this);
            _deploy = new FlatButton("开始部署", ButtonKind.Primary, Theme.GlyphPlay) { Visible = false, Margin = Padding.Empty };
            _deploy.Click += (s, e) => _app.ToggleProtection(this);
            _protRow.Controls.Add(_protTitle);
            _protRow.Controls.Add(_protText);
            _protRow.Controls.Add(_toggle);
            _protRow.Controls.Add(_deploy);
            prot.Add(_protRow);
            root.Controls.Add(prot);

            // 3. exit IPs, and what keeps protection running
            _refresh = new FlatButton("立即检查", ButtonKind.Ghost, Theme.GlyphRefresh) { Margin = Padding.Empty };
            _refresh.Click += (s, e) => _app.RefreshNow();
            _checked = new Label { AutoSize = true, ForeColor = Theme.Faint, Font = Theme.Small };
            var states = new Section(w, "状态", null, _checked, _refresh);
            _overseas = AddRow(states, "海外网站看到");
            _domestic = AddRow(states, "国内网站看到");
            _states = new StatusLine[StateRows.Length];
            for (int i = 0; i < StateRows.Length; i++) _states[i] = AddRow(states, StateRows[i]);
            root.Controls.Add(states);

            // 5. every feature, labelled
            root.Controls.Add(new Label { Text = "功能", AutoSize = true, Font = Theme.Strong, ForeColor = Theme.Muted, Margin = Ui.Pad(4, 2, 0, 8) });
            var tiles = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, MaximumSize = new Size(w + Ui.Px(8), 0), Margin = Padding.Empty };
            int tw2 = (w - Ui.Px(8)) / 2;
            tiles.Controls.Add(Tile(Theme.GlyphSwitch, "管理节点", "换住宅、加跳板、切换线路", tw2, () => _app.ShowNodes()));
            _tileAcceptance = Tile(Theme.GlyphTasks, "运行验收 1-8", "检查保护是否到位，不断网", tw2, () => _app.RunAcceptance(this));
            tiles.Controls.Add(_tileAcceptance);
            tiles.Controls.Add(Tile(Theme.GlyphSettings, "部署向导", "第一次使用，或重新部署", tw2, () => _app.ShowWizard()));
            tiles.Controls.Add(Tile(Theme.GlyphOpen, "打开 Clash Verge", "看节点延迟、连接和日志", tw2, () => _app.OpenClashVerge()));
            tiles.Controls.Add(Tile(Theme.GlyphPackage, "导出诊断包", "出问题时发给别人看，已脱敏", tw2, () => _app.ExportDiagnostics(this)));
            var help = Tile(Theme.GlyphHelp, "断网了怎么办？", "按步骤恢复上网", tw2, () => _app.ShowOfflineHelp(this));
            help.Tint = Theme.Warn;
            tiles.Controls.Add(help);
            root.Controls.Add(tiles);

            // 6. footer: the rest (restore, autostart, shortcut, about, quit)
            var foot = new Panel { Width = w, Height = Ui.Px(34), Margin = Ui.Pad(0, 0, 0, 0) };
            var more = new FlatButton("更多", ButtonKind.Ghost, Theme.GlyphMore) { Location = new Point(0, 0) };
            more.Click += (s, e) => _app.ShowMoreMenu(more);
            var ver = new Label { Text = "ClashGuard " + App.Version, AutoSize = true, ForeColor = Theme.Faint, Font = Theme.Small };
            foot.Controls.Add(more);
            foot.Controls.Add(ver);
            ver.Location = new Point(w - ver.PreferredWidth, (foot.Height - ver.PreferredHeight) / 2);
            root.Controls.Add(foot);

            _scroll.Controls.Add(root);
            Controls.Add(_scroll);
            FitToScreen();
        }

        /// <summary>For previews: pretend the screen's working area is this tall.</summary>
        public static int TestScreenHeight;

        /// <summary>Sizes the window to the content, capped at the screen height (the content then scrolls).</summary>
        void FitToScreen()
        {
            Size content = _root.GetPreferredSize(Size.Empty);
            int cw = _root.Left + content.Width + Ui.Px(14);
            int ch = _root.Top + content.Height + Ui.Px(10);
            Rectangle wa = (IsHandleCreated ? Screen.FromControl(this) : Screen.PrimaryScreen).WorkingArea;
            int screenH = TestScreenHeight > 0 ? TestScreenHeight : wa.Height;
            int chrome = Height - ClientSize.Height;
            int maxH = Math.Max(Ui.Px(240), screenH - Ui.Px(24) - chrome);
            bool scroll = ch > maxH;
            var size = new Size(cw + (scroll ? SystemInformation.VerticalScrollBarWidth : 0), Math.Min(ch, maxH));
            if (ClientSize != size) ClientSize = size;
        }

        static ActionTile Tile(char glyph, string title, string desc, int width, Action click)
        {
            var t = new ActionTile(glyph, title, desc, width);
            t.Click += (s, e) => click();
            return t;
        }

        /// <summary>One label / value row in a section.</summary>
        static StatusLine AddRow(Section s, string label)
        {
            int lw = Ui.Px(118);
            var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Ui.Pad(0, 3, 0, 3) };
            row.Controls.Add(new Label { Text = label, AutoSize = false, Width = lw, Height = Ui.Px(20), ForeColor = Theme.Muted, Margin = Padding.Empty, TextAlign = ContentAlignment.TopLeft });
            var v = new StatusLine(s.ContentWidth - lw) { AutoHide = false, Margin = Padding.Empty };
            v.Set(Mark.Wait, "检查中…");
            row.Controls.Add(v);
            s.Add(row);
            return v;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ActiveControl = null; // the switch would otherwise open with a focus ring
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Closing the panel only hides it; the tray keeps running.
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        public void PlaceNearTray()
        {
            PerformLayout();
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - Ui.Px(12), wa.Bottom - Height - Ui.Px(12));
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            // AutoSize grows the panel after it is placed (banner, long values): keep it on screen.
            if (!Visible) return;
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int x = Math.Min(Left, wa.Right - Width - Ui.Px(12));
            int y = Math.Min(Top, wa.Bottom - Height - Ui.Px(12));
            if (x != Left || y != Top) Location = new Point(Math.Max(wa.Left, x), Math.Max(wa.Top, y));
        }

        public void Render(LocalState l, ExitState x, Verdict v, bool busy, bool restricted, string exitNotice = null)
        {
            SuspendLayout();
            _banner.Visible = restricted;
            bool notice = !string.IsNullOrEmpty(exitNotice); // (Visible reads false until the window is shown)
            _notice.Visible = notice;
            if (notice) _noticeText.Set(Mark.Warn, exitNotice);

            // verdict
            Color soft, edge;
            switch (v.Severity)
            {
                case Severity.Good: case Severity.Info: soft = Theme.GoodSoft; edge = Theme.GoodSoft2; break;
                case Severity.Warn: soft = Theme.WarnSoft; edge = Theme.WarnSoft2; break;
                case Severity.Bad: soft = Theme.BadSoft; edge = Theme.BadSoft2; break;
                default: soft = Theme.Surface; edge = Theme.Border; break;
            }
            _hero.BackColor = soft;
            _hero.BorderColor = edge;
            Image old = _icon.Image;
            _icon.Image = TrayApp.BitmapFor(v, Ui.Px(48));
            if (old != null) old.Dispose();
            _headline.Text = v.Headline;
            Color hc = TrayApp.ColorFor(v);
            _headline.ForeColor = hc == SystemColors.ControlText ? Theme.Text : hc;
            _advice.Text = v.Advice;
            _advice.Location = new Point(_headline.Left, _headline.Bottom + Ui.Px(4));
            _hero.Height = Math.Max(_icon.Bottom, _advice.Bottom) + Ui.Px(16);
            _hero.Invalidate();

            // protection
            bool deployed = l != null && l.Deployed;
            bool on = deployed && !l.OffFlag && l.FirewallBlock;
            _protText.Text = l == null ? "正在检查…" :
                !l.Deployed ? "还没部署。部署后，代理一断开就自动断网，不会漏出真实 IP。" :
                l.OffFlag ? "已关闭：代理断开时，程序会直接用真实 IP 上网。\n打开开关重新保护。" :
                l.FirewallBlock ? "已开启：代理断开时自动断网。\n出站默认阻断 · 放行规则 " + l.GuardRules + " 条" :
                "异常：" + l.FirewallDetail + "。\n打开开关重新开启保护。";
            _protText.ForeColor = l != null && l.Deployed && !l.OffFlag && !l.FirewallBlock ? Theme.Bad : Theme.Muted;
            // (Visible reads false until the window is shown, so decide from the state.)
            bool showDeploy = l != null && !deployed;
            _toggle.Visible = !showDeploy;
            _toggle.Checked = on;
            _toggle.Enabled = l != null && (on ? l.Deployed : Paths.ScriptsDir != null);
            _deploy.Visible = showDeploy;
            _deploy.Enabled = Paths.ScriptsDir != null;
            _protText.Location = new Point(0, _protTitle.Bottom + Ui.Px(4));
            Control right = showDeploy ? (Control)_deploy : _toggle;
            int h = Math.Max(_protText.Bottom, right.Height);
            right.Location = new Point(_protRow.Width - right.Width, Math.Max(0, (h - right.Height) / 2));
            _protRow.Height = h + Ui.Px(2);

            // exits
            SetExit(_domestic, x == null ? null : x.Domestic, busy, false);
            SetExit(_overseas, x == null ? null : x.Overseas, busy, x != null && Probe.IsLeak(x));
            _refresh.Enabled = !busy;

            // runtime
            if (l != null)
            {
                _states[0].Set(l.TunUp ? Mark.Ok : Mark.Fail, l.TunUp ? "已连接（Meta）" : "未连接");
                _states[1].Set(!l.ServiceInstalled ? Mark.Fail : l.ServiceRunning ? Mark.Ok : Mark.Fail,
                    !l.ServiceInstalled ? "未安装" : l.ServiceRunning ? "运行中" : "已停止");
                Mark wm;
                string wt = Watchdog(l, out wm);
                _states[2].Set(wm, wt);
                _checked.Text = "上次检查 " + l.Time.ToString("HH:mm:ss");
                _checked.Location = new Point(_refresh.Left - Ui.Px(6) - _checked.PreferredWidth, (_checked.Parent.Height - _checked.PreferredHeight) / 2);
            }
            _tileAcceptance.Enabled = Paths.ScriptsDir != null;
            ResumeLayout(true);
            FitToScreen();
        }

        static void SetExit(StatusLine line, ExitInfo e, bool busy, bool leak)
        {
            if (e == null) { line.Set(Mark.Wait, busy ? "检查中…" : "—"); return; }
            if (!e.Ok) { line.Set(Mark.Fail, "连不上（" + e.Error + "）"); return; }
            line.Set(leak ? Mark.Fail : Mark.Ok, e.Ip + (string.IsNullOrEmpty(e.Where) ? "" : " · " + e.Where));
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
}
