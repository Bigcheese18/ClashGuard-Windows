using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace ClashGuard
{
    // The main window's own pieces: the side bar and its items, the status banner with its
    // route map, the three sites' scores under it and the "who sees what" rows.

    /// <summary>The bar down the left of the main window, with a line on its right edge.</summary>
    sealed class SideBar : Panel
    {
        public SideBar()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Theme.Rail;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, Width - 1, 0, Width - 1, Height);
        }
    }

    /// <summary>
    /// One entry in the side bar: a glyph and a label (the glyph alone when collapsed).
    /// The selected one (the page shown) is tinted.
    /// </summary>
    sealed class NavItem : Painted
    {
        public char Glyph;
        public Color Tint = Theme.Muted;
        bool _selected, _collapsed;

        public NavItem(char glyph, string text)
        {
            SetStyle(ControlStyles.Selectable | ControlStyles.StandardClick, true);
            SetStyle(ControlStyles.StandardDoubleClick, false);
            Glyph = glyph;
            Text = text;
            Cursor = Cursors.Hand;
            TabStop = true;
            Height = Ui.Px(40);
            Margin = Padding.Empty;
        }

        public bool Selected { get { return _selected; } set { _selected = value; Invalidate(); } }
        public bool Collapsed { get { return _collapsed; } set { _collapsed = value; Invalidate(); } }

        protected override bool IsInputKey(Keys keyData) { return keyData == Keys.Enter || base.IsInputKey(keyData); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { e.Handled = true; if (Enabled) OnClick(EventArgs.Empty); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            ClearBack(g);
            bool on = Enabled;
            Color fill = _selected ? Theme.AccentSoft : on && Down ? Theme.Pressed : on && Hot ? Theme.Hover : Color.Transparent;
            if (fill.A > 0) Theme.FillRound(g, ClientRectangle, Ui.Px(Theme.RadiusSm + 2), fill);
            if (_selected)
            {
                // a short accent bar on the left edge
                int bh = Ui.Px(16);
                Theme.FillRound(g, new Rectangle(0, (Height - bh) / 2, Ui.Px(3), bh), Ui.Px(2), Theme.Accent);
            }
            Color glyphColor = !on ? Theme.Faint : _selected ? Theme.Accent : Tint;
            Color textColor = !on ? Theme.Faint : _selected ? Theme.Accent : Theme.Text;
            int gs = Ui.Px(20);
            if (_collapsed)
            {
                using (Font f = Theme.IconFont(11.5f)) Theme.DrawGlyph(g, Glyph, f, glyphColor, new Rectangle((Width - gs) / 2, (Height - gs) / 2, gs, gs));
            }
            else
            {
                int x = Ui.Px(14);
                using (Font f = Theme.IconFont(11.5f)) Theme.DrawGlyph(g, Glyph, f, glyphColor, new Rectangle(x, (Height - gs) / 2, gs, gs));
                int tx = x + gs + Ui.Px(12);
                TextRenderer.DrawText(g, Text, _selected ? Theme.Strong : Theme.Body, new Rectangle(tx, 0, Width - tx - Ui.Px(8), Height), textColor,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
            if (Focused && ShowFocusCues)
            {
                var r = ClientRectangle;
                r.Inflate(-1, -1);
                Theme.FillRound(g, r, Ui.Px(8), Color.Transparent, Theme.Accent, 1f);
            }
        }
    }

    /// <summary>
    /// The side bar's status, above 遇到问题: a dot in the state's color, the state in a few words
    /// and the overseas exit under it, so they show on every page (the dot alone when the side bar
    /// is collapsed). Clicking it opens the overview.
    /// </summary>
    sealed class SideStatus : Painted
    {
        Color _dot = Theme.Faint;
        string _title = "", _sub = "";
        bool _collapsed;

        public SideStatus()
        {
            SetStyle(ControlStyles.StandardClick, true);
            SetStyle(ControlStyles.StandardDoubleClick, false);
            Cursor = Cursors.Hand;
            Margin = Padding.Empty;
        }

        public bool Collapsed { get { return _collapsed; } set { _collapsed = value; Invalidate(); } }

        /// <summary>The height it wants: one line, or two with the exit.</summary>
        public int Want { get { return _collapsed ? Ui.Px(40) : Ui.Px(_sub.Length > 0 ? 54 : 40); } }

        public void Set(Color dot, string title, string sub)
        {
            if (dot == _dot && title == _title && sub == _sub) return;
            _dot = dot;
            _title = title ?? "";
            _sub = sub ?? "";
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            ClearBack(g);
            Color fill = Down ? Theme.Pressed : Hot ? Theme.Hover : Theme.Mix(Theme.Rail, Theme.Hover, 0.55f);
            Theme.FillRound(g, ClientRectangle, Ui.Px(Theme.RadiusSm + 2), fill);
            int d = Ui.Px(10);
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_collapsed)
            {
                using (var b = new SolidBrush(_dot)) g.FillEllipse(b, (Width - d) / 2f, (Height - d) / 2f, d, d);
                g.SmoothingMode = old;
                return;
            }
            const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
            int th = TextRenderer.MeasureText("中", Theme.Strong).Height, sh = TextRenderer.MeasureText("中", Theme.Small).Height;
            int top = (Height - th - (_sub.Length > 0 ? sh + Ui.Px(1) : 0)) / 2;
            // the dot in the side bar's glyph column
            int gx = Ui.Px(14), gs = Ui.Px(20);
            using (var halo = new SolidBrush(Color.FromArgb(60, _dot)))
                g.FillEllipse(halo, gx + (gs - d) / 2f - Ui.Px(3), top + (th - d) / 2f - Ui.Px(3), d + Ui.Px(6), d + Ui.Px(6));
            using (var b = new SolidBrush(_dot)) g.FillEllipse(b, gx + (gs - d) / 2f, top + (th - d) / 2f, d, d);
            g.SmoothingMode = old;
            int tx = gx + gs + Ui.Px(12), tw = Width - tx - Ui.Px(8);
            TextRenderer.DrawText(g, _title, Theme.Strong, new Rectangle(tx, top, tw, th), Theme.Text, one);
            if (_sub.Length > 0)
                TextRenderer.DrawText(g, _sub, Theme.Small, new Rectangle(tx, top + th + Ui.Px(1), tw, sh), Theme.Muted, one);
        }
    }

    /// <summary>The verdict card: the card color with a soft glow of the result's color from the top left.</summary>
    sealed class HeroCard : Card
    {
        public Color Tint = Theme.Surface;

        public HeroCard()
        {
            Padding = Padding.Empty;
            Margin = Padding.Empty;
        }

        protected override void OnPaintBackground(PaintEventArgs e) { PaintTo(e.Graphics); }

        /// <summary>Paints the card's background behind <paramref name="child"/> into the child's graphics.</summary>
        public void PaintBackFor(Control child, Graphics g)
        {
            GraphicsState st = g.Save();
            g.TranslateTransform(-child.Left, -child.Top);
            PaintTo(g);
            g.Restore(st);
        }

        void PaintTo(Graphics g)
        {
            g.Clear(Parent != null ? Theme.BackOf(Parent) : Theme.Bg);
            if (Width <= 2 || Height <= 2) return;
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rf = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
            using (GraphicsPath path = Theme.Round(rf, Ui.Px(Theme.RadiusLg)))
            {
                using (var b = new SolidBrush(Theme.Surface)) g.FillPath(b, path);
                if (Tint != Theme.Surface)
                {
                    GraphicsState st = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    float gw = Math.Max(Width * 0.8f, Ui.Px(420)), gh = Math.Max(Height * 1.5f, Ui.Px(260));
                    var box = new RectangleF(-gw * 0.3f, -gh * 0.5f, gw, gh);
                    using (var glow = new GraphicsPath())
                    {
                        glow.AddEllipse(box);
                        using (var pb = new PathGradientBrush(glow))
                        {
                            pb.CenterPoint = new PointF(box.X + box.Width / 2, box.Y + box.Height / 2);
                            pb.CenterColor = Tint;
                            pb.SurroundColors = new[] { Theme.Surface };
                            pb.Blend = new Blend { Positions = new[] { 0f, 0.5f, 1f }, Factors = new[] { 0f, 0.6f, 1f } };
                            g.FillPath(pb, glow);
                        }
                    }
                    g.Restore(st);
                }
                using (var pen = new Pen(BorderColor)) g.DrawPath(pen, path);
            }
            g.SmoothingMode = old;
        }
    }

    /// <summary>
    /// The way out drawn as a line of stops (this PC → the TUN adapter → the proxy exit →
    /// overseas sites). Traffic that gets through shows as dots running along the line; a cut
    /// shows the gap and a word on what it means; a leak arcs from this PC straight to the
    /// sites in red. The dots stop when Windows animations are off.
    /// </summary>
    sealed class RouteMap : Painted
    {
        public enum Link { Idle, Flow, Cut }

        public sealed class Stop
        {
            public char Glyph;
            public string Title = "", Line1 = "", Line2 = "";
            public Mark Mark = Mark.Wait;
        }

        /// <summary>Previews draw one still frame.</summary>
        public static bool Still;

        Stop[] _stops = new Stop[0];
        Link[] _links = new Link[0];
        Mark[] _linkMarks = new Mark[0];
        string[] _linkNotes = new string[0];
        string _leak;
        string _jump, _jumpType, _res; // the nodes in use, shown under the map
        readonly Timer _timer = new Timer { Interval = 40 };
        float _phase = 0.3f;

        public RouteMap()
        {
            _timer.Tick += (s, e) =>
            {
                Form f = FindForm();
                if (!Visible || f == null || !f.Visible || f.WindowState == FormWindowState.Minimized) return;
                _phase = (_phase + 0.01f) % 1f;
                Invalidate();
            };
        }

        /// <summary>
        /// The stops and the links between them (one fewer). <paramref name="linkMarks"/> colors a cut
        /// (Warn: blocked on purpose; Fail: broken); <paramref name="leak"/>, when set, is the leak's label.
        /// </summary>
        public void Set(Stop[] stops, Link[] links, Mark[] linkMarks, string[] linkNotes, string leak)
        {
            _stops = stops;
            _links = links;
            _linkMarks = linkMarks;
            _linkNotes = linkNotes;
            _leak = leak;
            _timer.Enabled = !Still && Theme.Animations && Array.IndexOf(links, Link.Flow) >= 0;
            Height = HeightNeeded();
            Invalidate();
        }

        /// <summary>
        /// The jump (with its protocol, e.g. hysteria2) and the residential node in use; either may
        /// be null, both null: nothing shown under the map.
        /// </summary>
        public void SetHops(string jump, string jumpType, string residential)
        {
            if (jump == _jump && jumpType == _jumpType && residential == _res) return;
            _jump = jump;
            _jumpType = jumpType;
            _res = residential;
            Height = HeightNeeded();
            Invalidate();
        }

        bool HasHops { get { return _jump != null || _res != null; } }

        /// <summary>The strip under the map: a rule, then a small label over each value.</summary>
        int FootH { get { return Ui.Px(16) + 1 + Ui.Px(12) + LineH(Theme.Small) + Ui.Px(5) + LineH(Theme.Body) + Ui.Px(2); } }

        int TopRoom { get { return _leak != null ? Ui.Px(40) : Ui.Px(6); } }
        int D { get { return Ui.Px(46); } }
        static int LineH(Font f) { return TextRenderer.MeasureText("中", f).Height; }

        int HeightNeeded()
        {
            return TopRoom + D + Ui.Px(12) + LineH(Theme.Strong) + Ui.Px(2) + LineH(Theme.Body) + LineH(Theme.Small) + Ui.Px(4) +
                   (HasHops ? FootH : 0);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            ClearBack(g);
            int n = _stops.Length;
            if (n == 0) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int d = D;
            float col = Width / (float)n;
            float cy = TopRoom + d / 2f;
            var cx = new float[n];
            for (int i = 0; i < n; i++) cx[i] = col * i + col / 2f;

            // the links under the stops
            for (int i = 0; i < n - 1 && i < _links.Length; i++)
            {
                float x0 = cx[i] + d / 2f + Ui.Px(8), x1 = cx[i + 1] - d / 2f - Ui.Px(8);
                if (x1 <= x0) continue;
                switch (_links[i])
                {
                    case Link.Flow: DrawFlow(g, x0, x1, cy, i); break;
                    case Link.Cut: DrawCut(g, x0, x1, cy, i < _linkMarks.Length ? _linkMarks[i] : Mark.Fail, i < _linkNotes.Length ? _linkNotes[i] : null); break;
                    default:
                        using (var pen = new Pen(Theme.BorderStrong, Ui.Px(2)) { DashStyle = DashStyle.Dot })
                            g.DrawLine(pen, x0, cy, x1, cy);
                        break;
                }
            }

            if (_leak != null) DrawLeak(g, cx[0], cx[n - 1], cy - d / 2f);

            // the stops
            const TextFormatFlags one = TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
            for (int i = 0; i < n; i++)
            {
                Stop s = _stops[i];
                bool wait = s.Mark == Mark.Wait || s.Mark == Mark.None;
                Color c = wait ? Theme.Faint : Marks.Color(s.Mark);
                var r = new RectangleF(cx[i] - d / 2f, cy - d / 2f, d, d);
                if (!wait)
                    using (var halo = new SolidBrush(Color.FromArgb(28, c)))
                        g.FillEllipse(halo, r.X - Ui.Px(6), r.Y - Ui.Px(6), r.Width + Ui.Px(12), r.Height + Ui.Px(12));
                using (var b = new SolidBrush(wait ? Theme.Hover : Theme.Tint(c, 0.8f))) g.FillEllipse(b, r);
                using (var pen = new Pen(wait ? Theme.BorderStrong : c, 1.5f)) g.DrawEllipse(pen, r);
                using (Font f = Theme.IconFont(14f))
                    Theme.DrawGlyph(g, s.Glyph, f, c, Rectangle.Round(r));

                int tw = (int)col - Ui.Px(12), tx = (int)(cx[i] - tw / 2f);
                int y = (int)r.Bottom + Ui.Px(12);
                int th = LineH(Theme.Strong), bh = LineH(Theme.Body), sh = LineH(Theme.Small);
                TextRenderer.DrawText(g, s.Title, Theme.Strong, new Rectangle(tx, y, tw, th), wait ? Theme.Muted : Theme.Text, one);
                y += th + Ui.Px(2);
                TextRenderer.DrawText(g, s.Line1, Theme.Body, new Rectangle(tx, y, tw, bh),
                    s.Mark == Mark.Fail ? Theme.BadText : s.Mark == Mark.Warn ? Theme.WarnText : wait ? Theme.Faint : Theme.Text2, one);
                y += bh;
                TextRenderer.DrawText(g, s.Line2, Theme.Small, new Rectangle(tx, y, tw, sh), Theme.Muted, one);
            }
            if (HasHops) DrawNodes(g);
        }

        /// <summary>One column of the strip under the map.</summary>
        sealed class FootCell
        {
            public string Label, Value, Tag;
            public Color Dot = Color.Empty;
        }

        /// <summary>线路 (the kind of route), then the node or nodes it uses, in the order traffic goes.</summary>
        List<FootCell> FootCells()
        {
            var cells = new List<FootCell>();
            bool chain = _jump != null && _res != null;
            cells.Add(new FootCell { Label = L.T("线路", "Route"), Value = chain ? L.T("链式代理", "Chained") : _jump != null ? L.T("直连", "Direct") : L.T("只用住宅", "Residential only") });
            if (_jump != null)
                cells.Add(new FootCell { Label = chain ? L.T("跳板", "Jump") : L.T("出口节点", "Exit node"), Value = _jump, Tag = Protocol(_jumpType), Dot = Theme.Info });
            if (_res != null)
                cells.Add(new FootCell { Label = L.T("住宅出口", "Residential exit"), Value = _res, Tag = "SOCKS5", Dot = Theme.GoodText });
            return cells;
        }

        /// <summary>A protocol as it is usually written (hysteria2 → Hysteria2); null when unknown.</summary>
        static string Protocol(string type)
        {
            switch ((type ?? "").Trim().ToLowerInvariant())
            {
                case "": return null;
                case "hysteria2": return "Hysteria2";
                case "hysteria": return "Hysteria";
                case "vless": return "VLESS";
                case "vmess": return "VMess";
                case "trojan": return "Trojan";
                case "ss": return "Shadowsocks";
                case "ssr": return "ShadowsocksR";
                case "tuic": return "TUIC";
                case "anytls": return "AnyTLS";
                case "wireguard": return "WireGuard";
                case "socks5": return "SOCKS5";
                case "http": return "HTTP";
                default: return type.Trim().ToUpperInvariant();
            }
        }

        /// <summary>
        /// Under the map, after a thin rule: 线路 链式代理 | 跳板 ● name [Hysteria2] | 住宅出口 ● name [SOCKS5],
        /// each a small label over its value, centered, with a divider between them.
        /// </summary>
        void DrawNodes(Graphics g)
        {
            const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            List<FootCell> cells = FootCells();
            int n = cells.Count;
            int lh = LineH(Theme.Small), vh = LineH(Theme.Body);
            int inset = Ui.Px(28), gap = Ui.Px(56), dot = Ui.Px(7), dotGap = Ui.Px(8), tagGap = Ui.Px(8), tagPad = Ui.Px(7);
            int tagH = lh + Ui.Px(3);
            int top = Height - FootH;
            int ruleY = top + Ui.Px(16);
            using (var pen = new Pen(Color.FromArgb(40, Theme.Text))) g.DrawLine(pen, inset, ruleY, Width - inset, ruleY);
            int y = ruleY + 1 + Ui.Px(12), vy = y + lh + Ui.Px(5);

            // Widths: each column as wide as its label or value; a long name gives way first.
            var size = new Size(int.MaxValue, int.MaxValue);
            var nameW = new int[n];
            var tagW = new int[n];
            var colW = new int[n];
            int room = Math.Max(Ui.Px(120), (Width - inset * 2 - gap * (n - 1)) / n);
            for (int i = 0; i < n; i++)
            {
                FootCell c = cells[i];
                int lw = TextRenderer.MeasureText(c.Label, Theme.Small, size, one).Width;
                nameW[i] = TextRenderer.MeasureText(c.Value, Theme.Body, size, one).Width;
                tagW[i] = c.Tag != null ? TextRenderer.MeasureText(c.Tag, Theme.Small, size, one).Width + tagPad * 2 : 0;
                int extra = (c.Dot != Color.Empty ? dot + dotGap : 0) + (c.Tag != null ? tagGap + tagW[i] : 0);
                if (extra + nameW[i] > room) nameW[i] = Math.Max(Ui.Px(48), room - extra);
                colW[i] = Math.Max(lw, extra + nameW[i]);
            }
            int total = colW.Sum() + gap * (n - 1);
            int x = Math.Max(inset, (Width - total) / 2);
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int i = 0; i < n; i++)
            {
                FootCell c = cells[i];
                if (i > 0)
                    using (var pen = new Pen(Color.FromArgb(40, Theme.Text)))
                    {
                        int dx = x - gap / 2;
                        g.DrawLine(pen, dx, y + Ui.Px(2), dx, vy + vh - Ui.Px(2));
                    }
                TextRenderer.DrawText(g, c.Label, Theme.Small, new Rectangle(x, y, colW[i], lh), Theme.Faint, one | TextFormatFlags.EndEllipsis);
                int cx = x;
                if (c.Dot != Color.Empty)
                {
                    using (var b = new SolidBrush(c.Dot)) g.FillEllipse(b, cx, vy + (vh - dot) / 2f, dot, dot);
                    cx += dot + dotGap;
                }
                TextRenderer.DrawText(g, c.Value, Theme.Body, new Rectangle(cx, vy, nameW[i], vh), Theme.Text,
                    one | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
                cx += nameW[i] + tagGap;
                if (c.Tag != null)
                {
                    var r = new Rectangle(cx, vy + (vh - tagH) / 2, tagW[i], tagH);
                    Theme.FillRound(g, r, Ui.Px(4), Color.FromArgb(14, Theme.Text), Color.FromArgb(46, Theme.Text));
                    TextRenderer.DrawText(g, c.Tag, Theme.Small, r, Theme.Muted, one | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                x += colW[i] + gap;
            }
            g.SmoothingMode = old;
        }

        void DrawFlow(Graphics g, float x0, float x1, float cy, int index)
        {
            using (var pen = new Pen(Theme.Tint(Theme.Good, 0.55f), Ui.Px(2))) g.DrawLine(pen, x0, cy, x1, cy);
            const int dots = 3;
            for (int j = 0; j < dots; j++)
            {
                // each link offset a little, so the dots read as one stream along the whole line
                float t = (_phase + j / (float)dots + index * 0.13f) % 1f;
                float x = x0 + (x1 - x0) * t;
                int a = (int)(255 * Math.Sin(Math.PI * t));
                float r = Ui.Px(3);
                using (var glow = new SolidBrush(Color.FromArgb(a / 4, Theme.GoodText)))
                    g.FillEllipse(glow, x - r * 2.4f, cy - r * 2.4f, r * 4.8f, r * 4.8f);
                using (var dot = new SolidBrush(Color.FromArgb(a, Theme.GoodText)))
                    g.FillEllipse(dot, x - r, cy - r, r * 2, r * 2);
            }
        }

        void DrawCut(Graphics g, float x0, float x1, float cy, Mark mark, string note)
        {
            Color c = Marks.Color(mark);
            float mid = (x0 + x1) / 2f, gap = Ui.Px(16);
            using (var pen = new Pen(Theme.Tint(c, 0.45f), Ui.Px(2)) { DashStyle = DashStyle.Dash })
            {
                if (mid - gap > x0) g.DrawLine(pen, x0, cy, mid - gap, cy);
                if (mid + gap < x1) g.DrawLine(pen, mid + gap, cy, x1, cy);
            }
            int m = Ui.Px(18);
            Marks.Draw(g, mark, new Rectangle((int)(mid - m / 2f), (int)(cy - m / 2f), m, m));
            if (!string.IsNullOrEmpty(note))
            {
                int w = (int)(x1 - x0) + Ui.Px(40), h = LineH(Theme.Small);
                TextRenderer.DrawText(g, note, Theme.Small, new Rectangle((int)(mid - w / 2f), (int)(cy + m / 2f + Ui.Px(4)), w, h),
                    mark == Mark.Warn ? Theme.WarnText : Theme.BadText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
        }

        void DrawLeak(Graphics g, float xa, float xb, float topY)
        {
            float peak = Ui.Px(12);
            using (var pen = new Pen(Theme.Bad, Ui.Px(2)) { DashStyle = DashStyle.Dash, EndCap = LineCap.ArrowAnchor })
                g.DrawBezier(pen, xa, topY - Ui.Px(2), xa, peak, xb, peak, xb, topY - Ui.Px(4));
            Size ts = TextRenderer.MeasureText(_leak, Theme.Small, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            var tr = new Rectangle((int)((xa + xb - ts.Width) / 2f) - Ui.Px(8), (int)(peak + Ui.Px(6) - ts.Height / 2f) - Ui.Px(3),
                ts.Width + Ui.Px(16), ts.Height + Ui.Px(6));
            Theme.FillRound(g, tr, tr.Height / 2, Theme.BadSoft2, Theme.Tint(Theme.Bad, 0.4f));
            TextRenderer.DrawText(g, _leak, Theme.Small, tr, Theme.BadText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// One figure in the score strip: the site's glyph and name, the value in large type
    /// (colored by the result), an optional 0-100 bar, and one gray line saying what it means.
    /// With <see cref="Link"/> set it is a button too (it opens the site's page). Flat tiles sit
    /// side by side in one card, divided by thin lines, and light up on hover.
    /// </summary>
    sealed class StatTile : Card
    {
        public char Glyph;
        public string Label = "", Value = "—", Suffix = "", Caption = "";
        public Color ValueColor = Theme.Faint;
        public Color Tint = Theme.Accent;
        public int Score = -1;          // 0-100 draws the bar (low green, high red)
        public bool HigherIsBetter;     // the bar the other way round (high green)
        public bool Flat, DividerLeft, DividerTop;
        string _link;
        bool _hot;

        public StatTile(char glyph, string label, int width)
        {
            Glyph = glyph;
            Label = label;
            Width = width;
            Height = Ui.Px(136);
            Padding = Padding.Empty;
            Margin = Padding.Empty;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        /// <summary>Short text at the top right (e.g. 查看报告); setting it makes the tile clickable.</summary>
        public string Link
        {
            get { return _link; }
            set { _link = value; Cursor = value != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hot = false; Invalidate(); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (Flat)
            {
                Graphics g = e.Graphics;
                g.Clear(Theme.BackOf(Parent ?? this));
                if (_link != null && _hot)
                {
                    var r = ClientRectangle;
                    r.Inflate(-Ui.Px(5), -Ui.Px(5));
                    Theme.FillRound(g, r, Ui.Px(Theme.RadiusMd - 2), Theme.Hover);
                }
                using (var pen = new Pen(Theme.Border))
                {
                    int m = Ui.Px(18);
                    if (DividerLeft) g.DrawLine(pen, 0, m, 0, Height - m);
                    if (DividerTop) g.DrawLine(pen, m, 0, Width - m, 0);
                }
                return;
            }
            Color b = BorderColor;
            if (_link != null && _hot) BorderColor = Theme.Tint(Tint, 0.4f);
            base.OnPaintBackground(e);
            BorderColor = b;
        }

        public void Set(string value, Color color, string caption, string suffix = "", int score = -1)
        {
            Value = value ?? "—";
            ValueColor = color;
            Caption = caption ?? "";
            Suffix = suffix ?? "";
            Score = score;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            int pad = Ui.Px(20);
            int w = Width - pad * 2;

            // glyph and name, the link on the right
            int lh = TextRenderer.MeasureText("中", Theme.Body).Height;
            var ib = new Rectangle(pad, pad, Ui.Px(18), lh);
            using (Font f = Theme.IconFont(10.5f)) Theme.DrawGlyph(g, Glyph, f, Tint, ib);
            int lx = ib.Right + Ui.Px(8);
            int lw = Width - lx - pad;
            if (_link != null)
            {
                // In a narrow tile the label keeps its room: the link shrinks to its arrow.
                string link = _link + " ›";
                Size ls = TextRenderer.MeasureText(g, link, Theme.Small, new Size(int.MaxValue, int.MaxValue), one);
                int need = TextRenderer.MeasureText(g, Label, Theme.Body, new Size(int.MaxValue, int.MaxValue), one).Width;
                if (lw - ls.Width - Ui.Px(6) < need)
                {
                    link = "›";
                    ls = TextRenderer.MeasureText(g, link, Theme.Small, new Size(int.MaxValue, int.MaxValue), one);
                }
                TextRenderer.DrawText(g, link, Theme.Small, new Rectangle(Width - pad - ls.Width, ib.Y, ls.Width + 1, lh),
                    _hot ? Theme.Accent : Theme.Faint, TextFormatFlags.VerticalCenter | one);
                lw -= ls.Width + Ui.Px(6);
            }
            TextRenderer.DrawText(g, Label, Theme.Body, new Rectangle(lx, ib.Y, Math.Max(0, lw), lh), Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | one);

            // the value in the figures face (a word such as 去查询 in the text face), and its suffix
            Font vf = Theme.IsAscii(Value) ? Theme.Numeral : Theme.Stat;
            int vy = ib.Bottom + Ui.Px(8);
            Size vs = TextRenderer.MeasureText(g, Value, vf, new Size(int.MaxValue, int.MaxValue), one);
            int vw = Math.Min(vs.Width, w);
            TextRenderer.DrawText(g, Value, vf, new Rectangle(pad, vy, vw + 2, vs.Height), ValueColor, TextFormatFlags.EndEllipsis | one);
            if (Suffix.Length > 0 && vw < w)
            {
                Size ss = TextRenderer.MeasureText(g, Suffix, Theme.Body, new Size(int.MaxValue, int.MaxValue), one);
                TextRenderer.DrawText(g, Suffix, Theme.Body, new Rectangle(pad + vw + Ui.Px(4), vy + vs.Height - ss.Height - Ui.Px(5), w - vw - Ui.Px(4), ss.Height), Theme.Faint,
                    TextFormatFlags.EndEllipsis | one);
            }

            // what it means, at the bottom
            int ch = TextRenderer.MeasureText("中", Theme.Small).Height;
            int cy = Height - pad - ch;
            TextRenderer.DrawText(g, Caption, Theme.Small, new Rectangle(pad, cy, w, ch), Theme.Muted, TextFormatFlags.EndEllipsis | one);

            // the score bar between the value and the caption: a quiet track, the part up to the score lit
            if (Score >= 0)
            {
                int bh = Ui.Px(4);
                int by = cy - Ui.Px(10) - bh;
                var track = new RectangleF(pad, by, w, bh);
                float at = Math.Max(0, Math.Min(100, Score)) / 100f;
                SmoothingMode old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath path = Theme.Round(track, bh / 2f))
                using (var b = new SolidBrush(Theme.Hover))
                    g.FillPath(b, path);
                float lit = Math.Max(bh, track.Width * at);
                using (GraphicsPath path = Theme.Round(new RectangleF(track.X, track.Y, lit, bh), bh / 2f))
                using (var b = new SolidBrush(ValueColor))
                    g.FillPath(b, path);
                // the good end, marked so a low risk score still reads as good
                float tick = HigherIsBetter ? track.Right - Ui.Px(1) : track.X;
                using (var pen = new Pen(Theme.Tint(Theme.Good, 0.4f), 1f))
                    g.DrawLine(pen, tick, track.Y - Ui.Px(3), tick, track.Bottom + Ui.Px(3));
                g.SmoothingMode = old;
            }
        }
    }

    /// <summary>
    /// One row of the exit card: what is measured on the left (with the site that measured
    /// it under it in gray), the result on the right, a line under all but the last.
    /// </summary>
    sealed class SourceRow : Panel
    {
        public readonly StatusLine Value;
        readonly Label _what, _source;
        readonly int _labelW;
        public bool Last;

        public SourceRow(int width, string what, string source, int labelWidth)
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Theme.Surface;
            Width = width;
            Margin = Padding.Empty;
            _labelW = labelWidth;
            _what = new Label { Text = what, AutoSize = true, ForeColor = Theme.Text, Location = new Point(0, Ui.Px(10)), BackColor = Color.Transparent };
            _source = new Label { Text = source, AutoSize = true, ForeColor = Theme.Faint, Font = Theme.Small, BackColor = Color.Transparent, UseMnemonic = false };
            Value = new StatusLine(width - _labelW) { AutoHide = false, QuietTail = true, Margin = Padding.Empty, Location = new Point(_labelW, Ui.Px(10)) };
            Value.Set(Mark.Wait, L.T("检查中…", "Checking…"));
            Controls.Add(_what);
            Controls.Add(_source);
            Controls.Add(Value);
            Value.SizeChanged += (s, e) => Relayout();
            Relayout();
        }

        void Relayout()
        {
            _source.Location = new Point(0, _what.Bottom + Ui.Px(1));
            Height = Math.Max(_source.Bottom, Value.Bottom) + Ui.Px(10);
            Invalidate();
        }

        public void Set(Mark mark, string text) { Value.Set(mark, text); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!Last)
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        }
    }
}
