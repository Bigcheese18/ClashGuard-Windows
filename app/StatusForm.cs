using System;
using System.Drawing;
using System.Windows.Forms;

namespace ClashGuard
{
    /// <summary>The panel shown when the tray icon is clicked.</summary>
    sealed class StatusForm : Form
    {
        readonly TrayApp _app;
        readonly PictureBox _icon;
        readonly Label _headline;
        readonly Label _advice;
        readonly Label[] _values;
        readonly Button _toggle;
        readonly Button _refresh;
        readonly Button _diag;
        readonly LinkLabel _help;
        readonly Panel _banner;

        static readonly string[] Rows =
        {
            "断网保护", "虚拟网卡（TUN）", "Clash Verge 服务", "自愈任务", "国内出口", "海外出口", "上次检查",
        };

        public StatusForm(TrayApp app)
        {
            _app = app;
            Text = "ClashGuard";
            Font = Ui.Font;
            Icon = Icons.Get(Icons.Brand, Glyph.Check, 32);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.Manual;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = Ui.Pad(14, 12, 14, 10);

            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };

            // Shown only when antivirus is boxing the exe in (see TrayApp.Restricted).
            _banner = new Panel { AutoSize = true, BackColor = Color.FromArgb(254, 243, 199), Padding = Ui.Pad(10, 8, 10, 8), Margin = Ui.Pad(0, 0, 0, 10), Visible = false };
            var bannerText = new Label { AutoSize = true, MaximumSize = new Size(Ui.Px(400), 0), ForeColor = Color.FromArgb(120, 53, 15), Text = TrayApp.RestrictedText };
            var bannerLink = new LinkLabel { AutoSize = true, Text = "打开 ClashGuard 所在文件夹", Top = 0 };
            bannerLink.LinkClicked += (s, e) => Shell.Open(Paths.ExeDir);
            var bannerFlow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
            bannerFlow.Controls.Add(bannerText);
            bannerFlow.Controls.Add(bannerLink);
            _banner.Controls.Add(bannerFlow);
            root.Controls.Add(_banner);

            // Headline: shield + state + advice.
            var head = new TableLayoutPanel { ColumnCount = 2, RowCount = 2, AutoSize = true, Margin = Ui.Pad(0, 0, 0, 8) };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _icon = new PictureBox { Size = Ui.Size(40, 40), SizeMode = PictureBoxSizeMode.Zoom, Margin = Ui.Pad(0, 2, 10, 0) };
            _headline = new Label { AutoSize = true, Font = Ui.Big, Margin = Ui.Pad(0, 4, 0, 2) };
            _advice = new Label { AutoSize = true, MaximumSize = new Size(Ui.Px(380), 0), ForeColor = SystemColors.GrayText };
            head.Controls.Add(_icon, 0, 0);
            head.SetRowSpan(_icon, 2);
            head.Controls.Add(_headline, 1, 0);
            head.Controls.Add(_advice, 1, 1);
            root.Controls.Add(head);

            // Detail rows.
            var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Ui.Pad(0, 4, 0, 8) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.Px(120)));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _values = new Label[Rows.Length];
            for (int i = 0; i < Rows.Length; i++)
            {
                grid.Controls.Add(new Label { Text = Rows[i], AutoSize = true, ForeColor = SystemColors.GrayText, Margin = Ui.Pad(0, 3, 0, 3) }, 0, i);
                _values[i] = new Label { AutoSize = true, MaximumSize = new Size(Ui.Px(310), 0), Margin = Ui.Pad(0, 3, 0, 3) };
                grid.Controls.Add(_values[i], 1, i);
            }
            root.Controls.Add(grid);

            // Buttons.
            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Ui.Pad(0, 4, 0, 0) };
            _refresh = new Button { Text = "立即检查", AutoSize = true };
            _refresh.Click += (s, e) => _app.RefreshNow();
            _toggle = new Button { Text = "关闭保护", AutoSize = true };
            _toggle.Click += (s, e) => _app.ToggleProtection(this);
            _diag = new Button { Text = "导出诊断包", AutoSize = true };
            _diag.Click += (s, e) => _app.ExportDiagnostics(this);
            buttons.Controls.Add(_refresh);
            buttons.Controls.Add(_toggle);
            buttons.Controls.Add(_diag);
            root.Controls.Add(buttons);

            // Second row: what the tray's right-click menu offers, for people who never find
            // the tray icon (Windows 11 hides it under "^").
            var more = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Ui.Pad(0, 4, 0, 0) };
            var nodes = new Button { Text = "管理节点（加跳板 / 换住宅）", AutoSize = true };
            nodes.Click += (s, e) => _app.ShowNodes();
            var menu = new Button { Text = "更多功能 ▾", AutoSize = true };
            menu.Click += (s, e) => _app.ShowMenu(menu);
            more.Controls.Add(nodes);
            more.Controls.Add(menu);
            root.Controls.Add(more);

            _help = new LinkLabel { Text = "断网了怎么办？", AutoSize = true, Margin = Ui.Pad(2, 8, 0, 0) };
            _help.LinkClicked += (s, e) => _app.ShowOfflineHelp(this);
            root.Controls.Add(_help);

            Controls.Add(root);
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

        public void Render(LocalState l, ExitState x, Verdict v, bool busy, bool restricted)
        {
            _banner.Visible = restricted;
            Image old = _icon.Image;
            _icon.Image = TrayApp.BitmapFor(v, Ui.Px(40));
            if (old != null) old.Dispose();
            _headline.Text = v.Headline;
            _headline.ForeColor = TrayApp.ColorFor(v);
            _advice.Text = v.Advice;

            if (l != null)
            {
                _values[0].Text = !l.Deployed ? "未部署" :
                    l.OffFlag ? "已关闭" :
                    l.FirewallBlock ? "已开启（出站默认阻断，放行规则 " + l.GuardRules + " 条）" :
                    "异常（" + l.FirewallDetail + "）";
                _values[1].Text = l.TunUp ? "已连接（Meta）" : "未连接";
                _values[2].Text = !l.ServiceInstalled ? "未安装" : l.ServiceRunning ? "运行中" : "已停止";
                _values[3].Text = Watchdog(l);
                _values[6].Text = l.Time.ToString("HH:mm:ss");
            }
            _values[4].Text = Exit(x == null ? null : x.Domestic, busy);
            _values[5].Text = Exit(x == null ? null : x.Overseas, busy);

            bool protectedNow = l != null && l.Deployed && !l.OffFlag && l.FirewallBlock;
            _toggle.Text = protectedNow ? "关闭保护" : (l != null && !l.Deployed ? "开始部署" : "开启保护");
            _toggle.Enabled = protectedNow ? l.Deployed : Paths.ScriptsDir != null;
            _refresh.Enabled = !busy;
        }

        static string Watchdog(LocalState l)
        {
            if (!l.Deployed) return "—";
            if (l.OffFlag) return "已暂停（保护关闭）";
            if (!l.WatchdogLast.HasValue) return "没有运行记录";
            TimeSpan ago = DateTime.Now - l.WatchdogLast.Value;
            string when = ago.TotalSeconds < 90 ? (int)Math.Max(0, ago.TotalSeconds) + " 秒前" :
                          ago.TotalMinutes < 120 ? (int)ago.TotalMinutes + " 分钟前" :
                          l.WatchdogLast.Value.ToString("MM-dd HH:mm");
            if (l.WatchdogFailed) return "上次报错（" + when + "）";
            if (Probe.WatchdogStale(l)) return "超过 " + Probe.WatchdogStaleMinutes + " 分钟没运行（" + when + "）";
            return "正常（" + when + "）";
        }

        static string Exit(ExitInfo e, bool busy)
        {
            if (e == null) return busy ? "检查中…" : "—";
            if (!e.Ok) return "连不上（" + e.Error + "）";
            return e.Ip + (string.IsNullOrEmpty(e.Where) ? "" : " · " + e.Where);
        }
    }
}
