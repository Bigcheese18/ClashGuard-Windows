using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ClashGuard
{
    // Owner-drawn controls in the Theme look. Each is small and self-contained; the
    // forms only compose them.

    enum ButtonKind { Primary, Secondary, Ghost, Danger }

    /// <summary>The result mark drawn before a line: ✓ ✗ ○ ! i, or nothing.</summary>
    enum Mark { None, Ok, Fail, Wait, Warn, Info }

    static class Marks
    {
        public static Mark Of(bool? ok) { return ok == true ? Mark.Ok : ok == false ? Mark.Fail : Mark.Wait; }

        public static Color Color(Mark m)
        {
            switch (m)
            {
                case Mark.Ok: return Theme.Good;
                case Mark.Fail: return Theme.Bad;
                case Mark.Warn: return Theme.Warn;
                case Mark.Info: return Theme.Info;
                default: return Theme.Faint;
            }
        }

        public static Color Soft(Mark m)
        {
            switch (m)
            {
                case Mark.Ok: return Theme.GoodSoft;
                case Mark.Fail: return Theme.BadSoft;
                case Mark.Warn: return Theme.WarnSoft;
                case Mark.Info: return Theme.InfoSoft;
                default: return Theme.Hover;
            }
        }

        /// <summary>A filled circle with a dark check / cross / bang / i; a gray ring for Wait.</summary>
        public static void Draw(Graphics g, Mark m, Rectangle r)
        {
            if (m == Mark.None) return;
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rf = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            Color c = Color(m);
            if (m == Mark.Wait)
            {
                using (var pen = new Pen(c, Math.Max(1.5f, r.Width / 9f))) g.DrawEllipse(pen, rf.X + 1, rf.Y + 1, rf.Width - 2, rf.Height - 2);
                g.SmoothingMode = old;
                return;
            }
            using (var b = new SolidBrush(c)) g.FillEllipse(b, rf);
            float s = rf.Width, x = rf.X, y = rf.Y, w = Math.Max(1.4f, s * 0.12f);
            using (var pen = new Pen(Theme.OnAccent, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var wb = new SolidBrush(Theme.OnAccent))
            {
                switch (m)
                {
                    case Mark.Ok:
                        g.DrawLines(pen, new[] { new PointF(x + s * 0.28f, y + s * 0.52f), new PointF(x + s * 0.44f, y + s * 0.67f), new PointF(x + s * 0.72f, y + s * 0.36f) });
                        break;
                    case Mark.Fail:
                        g.DrawLine(pen, x + s * 0.34f, y + s * 0.34f, x + s * 0.66f, y + s * 0.66f);
                        g.DrawLine(pen, x + s * 0.66f, y + s * 0.34f, x + s * 0.34f, y + s * 0.66f);
                        break;
                    case Mark.Warn:
                        g.DrawLine(pen, x + s * 0.5f, y + s * 0.26f, x + s * 0.5f, y + s * 0.56f);
                        g.FillEllipse(wb, x + s * 0.5f - w * 0.6f, y + s * 0.72f - w * 0.6f, w * 1.2f, w * 1.2f);
                        break;
                    case Mark.Info:
                        g.DrawLine(pen, x + s * 0.5f, y + s * 0.46f, x + s * 0.5f, y + s * 0.74f);
                        g.FillEllipse(wb, x + s * 0.5f - w * 0.6f, y + s * 0.28f - w * 0.6f, w * 1.2f, w * 1.2f);
                        break;
                }
            }
            g.SmoothingMode = old;
        }
    }

    /// <summary>Base for painted controls: double-buffered, parent background behind rounded corners.</summary>
    abstract class Painted : Control
    {
        protected bool Hot, Down;

        protected Painted()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Font = Theme.Body;
            ForeColor = Theme.Text;
        }

        protected void ClearBack(Graphics g)
        {
            // On the tinted banner, show the gradient behind it rather than a flat box.
            var hero = Parent as HeroCard;
            if (hero != null) { hero.PaintBackFor(this, g); return; }
            g.Clear(Theme.BackOf(Parent ?? this));
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Hot = false; Down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { Down = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Down = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }

    /// <summary>A painted control whose height follows its wrapped text for the width it is given.</summary>
    abstract class Wrapping : Painted
    {
        protected abstract int HeightFor(int width);

        public void Fit()
        {
            if (Width <= 0) return;
            int h = HeightFor(Width);
            if (h != Height) Height = h;
        }

        public override Size GetPreferredSize(Size proposed) { return new Size(Width, HeightFor(Width)); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Fit(); Invalidate(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Fit();
        }

        protected static int TextHeight(string text, Font font, int width)
        {
            if (string.IsNullOrEmpty(text) || width <= 0) return 0;
            return TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding).Height;
        }

        protected static void DrawWrapped(Graphics g, string text, Font font, Color color, Rectangle r)
        {
            TextRenderer.DrawText(g, text, font, r, color, TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding);
        }
    }

    // ------------------------------------------------------------ buttons

    sealed class FlatButton : Painted, IButtonControl
    {
        ButtonKind _kind;
        char _glyph;

        public FlatButton(string text, ButtonKind kind = ButtonKind.Secondary, char glyph = '\0')
        {
            SetStyle(ControlStyles.Selectable | ControlStyles.StandardClick, true);
            SetStyle(ControlStyles.StandardDoubleClick, false);
            _kind = kind;
            _glyph = glyph;
            Text = text;
            Font = kind == ButtonKind.Primary ? Theme.Strong : Theme.Body;
            Cursor = Cursors.Hand;
            TabStop = true;
            Margin = Ui.Pad(0, 0, 8, 0);
            Padding = Ui.Pad(14, 0, 14, 0);
            AutoSize = true;
            Fit();
        }

        public ButtonKind Kind
        {
            get { return _kind; }
            set { _kind = value; Font = value == ButtonKind.Primary ? Theme.Strong : Theme.Body; Fit(); Invalidate(); }
        }

        public char Glyph
        {
            get { return _glyph; }
            set { _glyph = value; Fit(); Invalidate(); }
        }

        public DialogResult DialogResult { get; set; }
        public void NotifyDefault(bool value) { }

        public void PerformClick()
        {
            if (Enabled && Visible) OnClick(EventArgs.Empty);
        }

        bool HasGlyph { get { return _glyph != '\0' && Theme.Icon != null; } }

        public override Size GetPreferredSize(Size proposed)
        {
            string t = Text ?? "";
            Size ts = TextRenderer.MeasureText(t, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            int h = Math.Max(Ui.Px(32), ts.Height + Ui.Px(14));
            if (t.Length == 0) return new Size(h, h);
            int w = ts.Width + Padding.Horizontal + (HasGlyph ? Ui.Px(22) : 0);
            return new Size(Math.Max(w, MinimumSize.Width), h);
        }

        void Fit() { if (AutoSize) Size = GetPreferredSize(Size.Empty); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Fit(); Invalidate(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }

        protected override bool IsInputKey(Keys keyData) { return keyData == Keys.Enter || base.IsInputKey(keyData); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space) { Down = true; Invalidate(); }
            else if (e.KeyCode == Keys.Enter) { e.Handled = true; PerformClick(); }
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.KeyCode == Keys.Space && Down) { Down = false; Invalidate(); PerformClick(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && CanFocus) Focus();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            ClearBack(g);
            Color fill, fore;
            Color? border = null;
            bool on = Enabled;
            switch (_kind)
            {
                case ButtonKind.Primary:
                    // disabled: the same quiet look as any disabled button, not a dim green that still reads as "go"
                    fill = !on ? Theme.Disabled : Down ? Theme.AccentPressed : Hot ? Theme.AccentHover : Theme.Accent;
                    if (!on) border = Theme.Border;
                    fore = on ? Theme.OnAccent : Theme.Faint;
                    break;
                case ButtonKind.Danger:
                    fill = !on ? Theme.Surface : Down ? Theme.BadSoft2 : Hot ? Theme.BadSoft : Theme.Surface;
                    border = on ? Theme.Tint(Theme.Bad, 0.45f) : Theme.Border;
                    fore = on ? Theme.BadText : Theme.Faint;
                    break;
                case ButtonKind.Ghost:
                    fill = !on ? Color.Transparent : Down ? Theme.Pressed : Hot ? Theme.Hover : Color.Transparent;
                    fore = on ? Theme.Accent : Theme.Faint;
                    break;
                default:
                    fill = !on ? Theme.Disabled : Down ? Theme.Pressed : Hot ? Theme.Hover : Theme.Surface;
                    border = on ? Theme.BorderStrong : Theme.Border;
                    fore = on ? Theme.Text : Theme.Faint;
                    break;
            }
            Theme.FillRound(g, ClientRectangle, Ui.Px(Theme.RadiusSm), fill, border);
            if (Focused && ShowFocusCues)
            {
                var r = ClientRectangle;
                r.Inflate(-Ui.Px(2), -Ui.Px(2));
                Theme.FillRound(g, r, Ui.Px(5), Color.Transparent, _kind == ButtonKind.Primary ? Theme.OnAccent : Theme.Accent, 1.5f);
            }

            string t = Text ?? "";
            Size ts = TextRenderer.MeasureText(t, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            int gw = HasGlyph ? Ui.Px(16) : 0, gap = HasGlyph && t.Length > 0 ? Ui.Px(6) : 0;
            int total = gw + gap + ts.Width;
            int x = (Width - total) / 2;
            if (HasGlyph) Theme.DrawGlyph(g, _glyph, Theme.Icon, fore, new Rectangle(x, 0, gw, Height));
            if (t.Length > 0)
                TextRenderer.DrawText(g, t, Font, new Rectangle(x + gw + gap, 0, ts.Width + 2, Height), fore,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>A big button on the main panel: icon, title, one line saying what it is for.</summary>
    sealed class ActionTile : Painted
    {
        public string Title, Description;
        public char Glyph;
        public Color Tint = Theme.Accent;

        public ActionTile(char glyph, string title, string description, int width)
        {
            SetStyle(ControlStyles.Selectable | ControlStyles.StandardClick, true);
            SetStyle(ControlStyles.StandardDoubleClick, false);
            Glyph = glyph;
            Title = title;
            Description = description;
            Text = title;
            Cursor = Cursors.Hand;
            TabStop = true;
            Size = new Size(width, Ui.Px(60));
            Margin = Ui.Pad(0, 0, 8, 8);
        }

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
            Color fill = !on ? Theme.Disabled : Down ? Theme.Pressed : Hot ? Theme.Hover : Theme.Surface;
            Color border = on && (Hot || Focused) ? Theme.Tint(Tint, 0.45f) : Theme.Border;
            Theme.FillRound(g, ClientRectangle, Ui.Px(Theme.RadiusMd), fill, border);

            int pad = Ui.Px(12), box = Ui.Px(36);
            var ib = new Rectangle(pad, (Height - box) / 2, box, box);
            Theme.FillRound(g, ib, Ui.Px(8), on ? Theme.Tint(Tint, 0.82f) : Theme.Hover);
            using (Font f = Theme.IconFont(13f))
                Theme.DrawGlyph(g, Glyph, f, on ? Tint : Theme.Faint, ib);

            int tx = ib.Right + Ui.Px(10), tw = Width - tx - pad;
            int th = TextRenderer.MeasureText(Title, Theme.Strong).Height;
            int dh = TextRenderer.MeasureText(Description ?? "", Theme.Small).Height;
            int ty = (Height - th - dh - Ui.Px(1)) / 2;
            TextRenderer.DrawText(g, Title, Theme.Strong, new Rectangle(tx, ty, tw, th), on ? Theme.Text : Theme.Faint,
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, Description ?? "", Theme.Small, new Rectangle(tx, ty + th + Ui.Px(1), tw, dh), on ? Theme.Muted : Theme.Faint,
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>An on/off switch that only shows state: a click asks the owner to change it.</summary>
    sealed class ToggleSwitch : Painted
    {
        bool _checked;

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.Selectable | ControlStyles.StandardClick, true);
            SetStyle(ControlStyles.StandardDoubleClick, false);
            Size = Ui.Size(44, 22);
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        public bool Checked
        {
            get { return _checked; }
            set { if (_checked != value) { _checked = value; Invalidate(); } }
        }

        public Color OnColor = Theme.Good;

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.KeyCode == Keys.Space && Enabled) OnClick(EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            ClearBack(g);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width, Height);
            int rad = Height / 2;
            Color track = !Enabled ? Theme.Border : _checked ? (Hot ? Theme.Mix(OnColor, Theme.Text, 0.15f) : OnColor) : Theme.Surface;
            Theme.FillRound(g, r, rad, track, _checked && Enabled ? (Color?)null : (Enabled ? Theme.Muted : Theme.Faint));
            int d = Height - Ui.Px(Hot && Enabled ? 8 : 10);
            int y = (Height - d) / 2;
            int x = _checked ? Width - d - (Height - d) / 2 : (Height - d) / 2;
            using (var b = new SolidBrush(_checked ? Theme.OnAccent : Enabled ? Theme.Muted : Theme.Faint))
                g.FillEllipse(b, x, y, d, d);
            if (Focused && ShowFocusCues)
            {
                var fr = r;
                fr.Inflate(-1, -1);
                Theme.FillRound(g, fr, rad, Color.Transparent, Theme.Accent, 1f);
            }
        }
    }

    /// <summary>
    /// A radio-like option as a card: dot, bold title, gray description. It does not check
    /// itself; the owner sets <see cref="Checked"/> and handles Click.
    /// </summary>
    sealed class ChoiceCard : Wrapping
    {
        bool _checked;
        string _desc = "";
        string[] _route;   // a first line "本机 → 跳板 → 网站" drawn as chips
        string _rest = "";

        public ChoiceCard(string title, string description, int width)
        {
            SetStyle(ControlStyles.Selectable | ControlStyles.StandardClick, true);
            SetStyle(ControlStyles.StandardDoubleClick, false);
            Cursor = Cursors.Hand;
            TabStop = true;
            Text = title;
            _desc = description ?? "";
            Split();
            Margin = Ui.Pad(0, 0, 8, 6);
            Width = width;
            Fit();
        }

        public bool Checked
        {
            get { return _checked; }
            set { if (_checked != value) { _checked = value; Invalidate(); } }
        }

        public string Description
        {
            get { return _desc; }
            set { _desc = value ?? ""; Split(); Fit(); Invalidate(); }
        }

        /// <summary>A first line with arrows becomes the route (chips); the rest stays text.</summary>
        void Split()
        {
            _route = null;
            _rest = _desc;
            int nl = _desc.IndexOf('\n');
            string first = nl >= 0 ? _desc.Substring(0, nl) : _desc;
            if (first.IndexOf('→') < 0) return;
            var parts = new List<string>();
            foreach (string p in first.Split('→')) if (p.Trim().Length > 0) parts.Add(p.Trim());
            if (parts.Count < 2) return;
            _route = parts.ToArray();
            _rest = nl >= 0 ? _desc.Substring(nl + 1) : "";
        }

        int Pad { get { return Ui.Px(16); } }
        int Left0 { get { return Pad + Ui.Px(18) + Ui.Px(12); } }
        static int ChipH { get { return TextRenderer.MeasureText("中", Theme.Small).Height + Ui.Px(8); } }

        protected override int HeightFor(int width)
        {
            int w = width - Left0 - Pad;
            int th = TextHeight(Text, Theme.Strong, w);
            int dh = TextHeight(_rest, Theme.Body, w);
            return Pad + th + (_route != null ? Ui.Px(8) + RouteHeight(w) : 0) + (dh > 0 ? Ui.Px(8) + dh : 0) + Pad;
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.KeyCode == Keys.Space && Enabled) OnClick(EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            ClearBack(g);
            bool on = Enabled;
            Color fill = _checked && on ? Theme.AccentSoft : Hot && on ? Theme.Hover : Theme.Surface;
            Color border = _checked && on ? Theme.Accent : Hot && on ? Theme.BorderStrong : Theme.Border;
            Theme.FillRound(g, ClientRectangle, Ui.Px(Theme.RadiusMd), fill, border, _checked && on ? 1.5f : 1f);

            int pad = Pad, d = Ui.Px(18);
            int th = TextHeight(Text, Theme.Strong, Width - Left0 - pad);
            var dot = new Rectangle(pad, pad + Math.Max(0, (th - d) / 2), d, d);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color ring = !on ? Theme.Border : _checked ? Theme.Accent : Theme.Muted;
            using (var pen = new Pen(ring, Ui.Px(2) > 2 ? 2f : 1.5f)) g.DrawEllipse(pen, dot.X + 1, dot.Y + 1, d - 2, d - 2);
            if (_checked)
                using (var b = new SolidBrush(on ? Theme.Accent : Theme.Faint))
                    g.FillEllipse(b, dot.X + d * 0.27f, dot.Y + d * 0.27f, d * 0.46f, d * 0.46f);

            int x = Left0, w = Width - Left0 - pad, y = pad;
            DrawWrapped(g, Text, Theme.Strong, on ? Theme.Text : Theme.Faint, new Rectangle(x, y, w, th + 2));
            y += th;
            if (_route != null)
            {
                y += Ui.Px(8);
                DrawRoute(g, x, y, w, on);
                y += RouteHeight(w);
            }
            if (_rest.Length > 0)
                DrawWrapped(g, _rest, Theme.Body, on ? Theme.Muted : Theme.Faint, new Rectangle(x, y + Ui.Px(8), w, Height - y - Ui.Px(8)));
            if (Focused && ShowFocusCues)
            {
                // keyboard focus: a dotted ring, so it never reads as a second selected card
                var fr = ClientRectangle;
                fr.Inflate(-Ui.Px(4), -Ui.Px(4));
                using (GraphicsPath p = Theme.Round(fr, Ui.Px(Theme.RadiusMd - 3)))
                using (var pen = new Pen(Theme.Muted, 1f) { DashStyle = DashStyle.Dot })
                    g.DrawPath(pen, p);
            }
        }

        /// <summary>
        /// Where each chip and arrow goes in <paramref name="w"/> from (x0, y0): with full spacing,
        /// tighter when that does not fit on one line, wrapped when even that does not.
        /// </summary>
        void LayoutRoute(int x0, int y0, int w, List<Rectangle> chips, List<Rectangle> arrows)
        {
            const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            int h = ChipH;
            var az = new Size(Ui.Px(12), h); // a drawn arrow: the text arrow is full width in this font
            for (int pass = 0; pass < 2; pass++)
            {
                int padX = Ui.Px(pass == 0 ? 16 : 12), gap = Ui.Px(pass == 0 ? 7 : 4);
                chips.Clear();
                arrows.Clear();
                int x = x0, y = y0;
                bool wrapped = false;
                for (int i = 0; i < _route.Length; i++)
                {
                    int cw = TextRenderer.MeasureText(_route[i], Theme.Small, new Size(int.MaxValue, int.MaxValue), one).Width + padX;
                    int need = (i > 0 ? az.Width + gap : 0) + cw;
                    if (i > 0 && x + need > x0 + w) { x = x0; y += h + Ui.Px(6); wrapped = true; }
                    if (i > 0) { arrows.Add(new Rectangle(x, y, az.Width, h)); x += az.Width + gap; }
                    chips.Add(new Rectangle(x, y, cw, h));
                    x += cw + gap;
                }
                if (!wrapped) return;
            }
        }

        int RouteHeight(int w)
        {
            var chips = new List<Rectangle>();
            LayoutRoute(0, 0, w, chips, new List<Rectangle>());
            return chips.Count == 0 ? 0 : chips[chips.Count - 1].Bottom;
        }

        /// <summary>The route as chips: jumps sky blue, residentials green (as in the route views elsewhere).</summary>
        void DrawRoute(Graphics g, int x, int y, int w, bool on)
        {
            const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            var chips = new List<Rectangle>();
            var arrows = new List<Rectangle>();
            LayoutRoute(x, y, w, chips, arrows);
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Theme.Faint, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                foreach (Rectangle a in arrows)
                {
                    float cy = a.Y + a.Height / 2f, head = Ui.Px(4);
                    g.DrawLine(pen, a.X, cy, a.Right, cy);
                    g.DrawLines(pen, new[] { new PointF(a.Right - head, cy - head), new PointF(a.Right, cy), new PointF(a.Right - head, cy + head) });
                }
            g.SmoothingMode = old;
            for (int i = 0; i < _route.Length; i++)
            {
                string part = _route[i];
                Color fore, back;
                if (!on) { fore = Theme.Faint; back = Theme.Hover; }
                // (the route's words in either language: "本机 → 跳板 → 住宅" / "PC → Jump → Residential → Site")
                else if (part.Contains("跳板") || part.Contains("节点") || part.Contains("Jump") || part.Contains("Node")) { fore = Theme.Info; back = Theme.InfoSoft2; }
                else if (part.Contains("住宅") || part.Contains("Residential")) { fore = Theme.GoodText; back = Theme.GoodSoft2; }
                else { fore = Theme.Text2; back = Theme.Hover; }
                Rectangle r = chips[i];
                Theme.FillRound(g, r, r.Height / 2, back);
                TextRenderer.DrawText(g, part, Theme.Small, r, fore, one | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }
    }

    // ------------------------------------------------------------ text

    /// <summary>A small rounded label: 「正在用」, 「保存后用」, route hops.</summary>
    sealed class Pill : Painted
    {
        public Color Back = Theme.Hover;
        public Color Border = Color.Empty;

        public Pill(string text, Color fore, Color back, Font font = null)
        {
            Text = text;
            ForeColor = fore;
            Back = back;
            Font = font ?? Theme.Small;
            Margin = Ui.Pad(0, 0, 6, 0);
            Padding = Ui.Pad(8, 2, 8, 2);
            AutoSize = true;
            Size = GetPreferredSize(Size.Empty);
        }

        public override Size GetPreferredSize(Size proposed)
        {
            Size t = TextRenderer.MeasureText(Text ?? "", Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            return new Size(t.Width + Padding.Horizontal, t.Height + Padding.Vertical + Ui.Px(2));
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Size = GetPreferredSize(Size.Empty); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            ClearBack(e.Graphics);
            Theme.FillRound(e.Graphics, ClientRectangle, Height / 2, Back, Border.IsEmpty ? (Color?)null : Border);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>A result line: a mark (✓ ✗ ○ ! i) and wrapped text. Empty text hides it.</summary>
    sealed class StatusLine : Wrapping
    {
        Mark _mark;
        public bool AutoHide = true;
        public Color? TextColor;
        /// <summary>Lines after the first in gray: the result first, the details under it.</summary>
        public bool QuietTail;
        /// <summary>The font of the gray lines (default: the head's).</summary>
        public Font TailFont;
        /// <summary>Text where it would be after a mark also without one (lines of a list stay aligned).</summary>
        public bool Indent;

        public StatusLine(int width, Font font = null)
        {
            Font = font ?? Theme.Body;
            Margin = Ui.Pad(0, 2, 0, 6);
            Width = width;
            Fit();
        }

        public Mark Mark { get { return _mark; } }

        /// <summary>ok: true ✓, false ✗, null no mark (gray text).</summary>
        public void Set(bool? ok, string text) { Set(ok == null ? Mark.None : Marks.Of(ok), text); }

        public void Set(Mark mark, string text)
        {
            _mark = mark;
            Text = text ?? "";
            if (AutoHide) Visible = Text.Length > 0;
            Fit();
            Invalidate();
        }

        int MarkSize { get { return Ui.Px(16); } }
        int TextLeft { get { return _mark == Mark.None && !Indent ? 0 : MarkSize + Ui.Px(8); } }

        /// <summary>With <see cref="QuietTail"/>, the text split at its first line break.</summary>
        bool Split(out string head, out string tail)
        {
            string t = Text ?? "";
            int i = QuietTail ? t.IndexOf('\n') : -1;
            head = i < 0 ? t : t.Substring(0, i);
            tail = i < 0 ? null : t.Substring(i + 1);
            return i >= 0;
        }

        protected override int HeightFor(int width)
        {
            string head, tail;
            int tw = width - TextLeft;
            int th = Split(out head, out tail) ? TextHeight(head, Font, tw) + TextHeight(tail, TailFont ?? Font, tw) : TextHeight(Text, Font, tw);
            return Math.Max(th, _mark == Mark.None || Text.Length == 0 ? th : MarkSize) + Ui.Px(2);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            ClearBack(g);
            int line = TextRenderer.MeasureText("中", Font).Height;
            Marks.Draw(g, _mark, new Rectangle(0, Math.Max(0, (line - MarkSize) / 2) + Ui.Px(1), MarkSize, MarkSize));
            Color c = TextColor ?? (_mark == Mark.Fail ? Theme.BadText : _mark == Mark.None || _mark == Mark.Wait ? Theme.Muted : Theme.Text);
            var r = new Rectangle(TextLeft, Ui.Px(1), Width - TextLeft, Height);
            string head, tail;
            if (!Split(out head, out tail))
            {
                DrawWrapped(g, Text, Font, Enabled ? c : Theme.Faint, r);
                return;
            }
            DrawWrapped(g, head, Font, Enabled ? c : Theme.Faint, r);
            int hh = TextHeight(head, Font, r.Width);
            DrawWrapped(g, tail, TailFont ?? Font, Enabled ? Theme.Muted : Theme.Faint, new Rectangle(r.X, r.Y + hh, r.Width, Math.Max(0, r.Height - hh)));
        }
    }

    /// <summary>A tinted box with a mark and wrapped text, for results and warnings.</summary>
    sealed class Callout : Wrapping
    {
        Mark _mark = Mark.Info;

        public Callout(int width)
        {
            Font = Theme.Body;
            Margin = Ui.Pad(0, 0, 0, 10);
            Width = width;
            Fit();
        }

        public void Set(Mark mark, string text)
        {
            _mark = mark;
            Text = text ?? "";
            Fit();
            Invalidate();
        }

        public Mark Mark { get { return _mark; } }

        int Pad { get { return Ui.Px(12); } }
        int TextLeft { get { return Pad + (_mark == Mark.None ? 0 : Ui.Px(16) + Ui.Px(10)); } }

        protected override int HeightFor(int width)
        {
            return Math.Max(Ui.Px(16), TextHeight(Text, Font, width - TextLeft - Pad)) + Ui.Px(10) * 2;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            ClearBack(g);
            Theme.FillRound(g, ClientRectangle, Ui.Px(Theme.RadiusMd), Marks.Soft(_mark), Theme.Mix(Marks.Soft(_mark), Marks.Color(_mark), 0.3f));
            int line = TextRenderer.MeasureText("中", Font).Height;
            Marks.Draw(g, _mark, new Rectangle(Pad, Ui.Px(10) + Math.Max(0, (line - Ui.Px(16)) / 2) + Ui.Px(1), Ui.Px(16), Ui.Px(16)));
            Color c = _mark == Mark.Warn ? Theme.WarnText : _mark == Mark.Fail ? Theme.BadText : Theme.Text;
            DrawWrapped(g, Text, Font, c, new Rectangle(TextLeft, Ui.Px(10), Width - TextLeft - Pad, Height - Ui.Px(10)));
        }
    }

    /// <summary>A way out as a row of hops: 本机 → 跳板 → 住宅 → 网站.</summary>
    sealed class RouteView : FlowLayoutPanel
    {
        public enum Hop { End, Jump, Residential, Pending }

        public RouteView(int width)
        {
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            WrapContents = true;
            FlowDirection = FlowDirection.LeftToRight;
            MaximumSize = new Size(width, 0);
            Margin = Ui.Pad(0, 2, 0, 6);
            Padding = Padding.Empty;
        }

        public void Set(IList<KeyValuePair<Hop, string>> hops, bool pending = false)
        {
            SuspendLayout();
            foreach (Control c in Controls) c.Dispose();
            Controls.Clear();
            for (int i = 0; i < hops.Count; i++)
            {
                if (i > 0)
                    Controls.Add(new Label
                    {
                        Text = "→", AutoSize = true, ForeColor = pending ? Theme.Accent : Theme.Faint, Font = Theme.Strong,
                        Margin = Ui.Pad(0, 3, 6, 0),
                    });
                Color fore, back;
                switch (hops[i].Key)
                {
                    case Hop.Jump: fore = Theme.Info; back = Theme.InfoSoft2; break;
                    case Hop.Residential: fore = Theme.GoodText; back = Theme.GoodSoft2; break;
                    default: fore = Theme.Text; back = Theme.Hover; break;
                }
                var p = new Pill(hops[i].Value, fore, back, Theme.Body) { Margin = Ui.Pad(0, 0, 6, 4) };
                if (pending) { p.Back = Theme.Surface; p.Border = Theme.Accent; p.ForeColor = Theme.Accent; }
                Controls.Add(p);
            }
            ResumeLayout();
        }
    }

    // ------------------------------------------------------------ containers

    /// <summary>A rounded card on the window background.</summary>
    class Card : Panel
    {
        public Color BorderColor = Theme.Border;

        public Card()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Theme.Surface;
            Padding = Ui.Pad(16, 14, 16, 14);
            Margin = Ui.Pad(0, 0, 0, 12);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent != null ? Theme.BackOf(Parent) : Theme.Bg);
            Theme.FillRound(e.Graphics, ClientRectangle, Ui.Px(Theme.RadiusMd), BackColor, BorderColor);
        }
    }

    /// <summary>
    /// A card of a fixed width that grows with its content: an optional title row (with
    /// controls on the right), an optional gray subtitle, then <see cref="Body"/>.
    /// </summary>
    sealed class Section : Card
    {
        public readonly FlowLayoutPanel Body;
        public readonly int ContentWidth;
        readonly Label _title;

        public Section(int width, string title = null, string subtitle = null, params Control[] headerRight)
        {
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            MinimumSize = new Size(width, 0);
            MaximumSize = new Size(width, 0);
            ContentWidth = width - Padding.Horizontal;
            Body = new FlowLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty,
            };
            Controls.Add(Body);
            if (title != null)
            {
                // as tall as the tallest control on the right (a button is 32 px: in 28 its bottom was cut off), the title centered
                int hh = Ui.Px(28);
                foreach (Control c in headerRight) hh = Math.Max(hh, c.Height);
                var head = new Panel { Width = ContentWidth, Height = hh, Margin = Ui.Pad(0, 0, 0, subtitle != null ? 0 : 6) };
                _title = new Label { Text = title, AutoSize = true, Font = Theme.H2, ForeColor = Theme.Text, Location = new Point(0, Ui.Px(3) + (hh - Ui.Px(28)) / 2) };
                head.Controls.Add(_title);
                int x = ContentWidth;
                for (int i = headerRight.Length - 1; i >= 0; i--)
                {
                    Control c = headerRight[i];
                    x -= c.Width;
                    c.Location = new Point(x, Math.Max(0, (head.Height - c.Height) / 2));
                    c.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                    head.Controls.Add(c);
                    x -= Ui.Px(6);
                }
                Body.Controls.Add(head);
            }
            if (subtitle != null) Body.Controls.Add(Ui.Text(subtitle, ContentWidth, Theme.Muted, Ui.Pad(0, 0, 0, 10)));
        }

        public string Title { get { return _title != null ? _title.Text : ""; } set { if (_title != null) _title.Text = value; } }

        public void Add(params Control[] cs) { foreach (Control c in cs) Body.Controls.Add(c); }
    }

    /// <summary>A text box in a rounded border (green when focused), with gray placeholder text.</summary>
    sealed class InputBox : Panel
    {
        public readonly TextBox Box;

        public InputBox(int width, string placeholder, Font font = null)
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Theme.Surface;
            Size = new Size(width, Ui.Px(34));
            Margin = Ui.Pad(0, 0, 8, 0);
            Cursor = Cursors.IBeam;
            Box = new TextBox { BorderStyle = BorderStyle.None, Font = font ?? Theme.Mono, BackColor = Theme.Surface, ForeColor = Theme.Text };
            Controls.Add(Box);
            if (!string.IsNullOrEmpty(placeholder)) Theme.Cue(Box, placeholder);
            Box.GotFocus += (s, e) => Invalidate();
            Box.LostFocus += (s, e) => Invalidate();
            Box.EnabledChanged += (s, e) =>
            {
                Color c = Box.Enabled ? Theme.Surface : Theme.Disabled;
                BackColor = c;
                Box.BackColor = c;
                Invalidate();
            };
            Click += (s, e) => Box.Focus();
            Place();
        }

        void Place()
        {
            if (Box == null) return; // Size is set in the constructor before the box exists
            int pad = Ui.Px(10);
            Box.Width = Math.Max(10, Width - pad * 2);
            Box.Location = new Point(pad, Math.Max(0, (Height - Box.Height) / 2));
        }

        protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); Place(); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent != null ? Theme.BackOf(Parent) : Theme.Surface);
            bool focus = Box.Focused;
            Theme.FillRound(e.Graphics, ClientRectangle, Ui.Px(Theme.RadiusSm), BackColor, focus ? Theme.Accent : Theme.BorderStrong, focus ? 1.5f : 1f);
        }
    }

    /// <summary>One row of an <see cref="EntryList"/>.</summary>
    sealed class EntryRow
    {
        public string Title = "", Detail = "", Badge;
        public Mark BadgeMark = Mark.Ok; // Ok green, Info blue, Fail red, None gray
        public bool Dim;
        // A short result left of the badge (a latency), colored by NoteMark; NoteTip goes in the tooltip.
        public string Note, NoteTip;
        public Mark NoteMark = Mark.None;
    }

    /// <summary>
    /// A scrolling panel. Scrolling moves child windows by copying pixels, which can
    /// leave stale copies of painted controls; repaint everything after a scroll.
    /// </summary>
    class ScrollPanel : Panel
    {
        public ScrollPanel() { DoubleBuffered = true; ResizeRedraw = true; AutoScroll = true; Theme.DarkScroll(this); }

        protected override void OnScroll(ScrollEventArgs se)
        {
            base.OnScroll(se);
            Invalidate(true);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Invalidate(true);
        }
    }

    /// <summary>
    /// A list with two-line rows (bold name, gray detail) and a status badge on the
    /// right. Items stay the caller's objects; <see cref="Describe"/> turns one into a row.
    /// </summary>
    sealed class EntryList : ListBox
    {
        public Func<object, EntryRow> Describe;
        public string EmptyText = L.T("（空）", "(empty)");
        readonly ToolTip _tip = NewTip();

        static ToolTip NewTip() { var t = new ToolTip(); Theme.Tips(t); return t; }
        int _tipIndex = -1;

        public EntryList(int width, int rows)
        {
            DrawMode = DrawMode.OwnerDrawFixed;
            ItemHeight = Ui.Px(46);
            BorderStyle = BorderStyle.None;
            IntegralHeight = false;
            Font = Theme.Body;
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
            Theme.DarkScroll(this);
            Width = width;
            Height = ItemHeight * rows + Ui.Px(4);
            Margin = Ui.Pad(0, 0, 0, 8);
        }

        EntryRow RowOf(object o)
        {
            EntryRow r = Describe != null ? Describe(o) : null;
            return r ?? new EntryRow { Title = o == null ? "" : o.ToString() };
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            Graphics g = e.Graphics;
            using (var bg = new SolidBrush(Theme.Surface)) g.FillRectangle(bg, e.Bounds);
            if (e.Index < 0 || e.Index >= Items.Count) return;
            EntryRow row = RowOf(Items[e.Index]);
            bool sel = (e.State & DrawItemState.Selected) != 0;
            var r = new Rectangle(e.Bounds.X + Ui.Px(2), e.Bounds.Y + Ui.Px(2), e.Bounds.Width - Ui.Px(4), e.Bounds.Height - Ui.Px(4));
            if (sel)
            {
                Theme.FillRound(g, r, Ui.Px(6), Enabled ? Theme.AccentSoft2 : Theme.Hover);
                using (var b = new SolidBrush(Enabled ? Theme.Accent : Theme.Faint))
                    g.FillRectangle(b, r.X, r.Y + Ui.Px(10), Ui.Px(3), r.Height - Ui.Px(20));
            }
            else if (e.Index < Items.Count - 1)
            {
                using (var pen = new Pen(Theme.Border))
                    g.DrawLine(pen, e.Bounds.X + Ui.Px(12), e.Bounds.Bottom - 1, e.Bounds.Right - Ui.Px(12), e.Bounds.Bottom - 1);
            }

            int x = r.X + Ui.Px(12), right = r.Right - Ui.Px(10);
            if (!string.IsNullOrEmpty(row.Badge))
            {
                Color fore, back;
                switch (row.BadgeMark)
                {
                    case Mark.Ok: fore = Theme.GoodText; back = Theme.GoodSoft2; break;
                    case Mark.Info: fore = Theme.Info; back = Theme.Surface; break;
                    case Mark.Fail: fore = Theme.BadText; back = Theme.BadSoft2; break;
                    case Mark.Warn: fore = Theme.WarnText; back = Theme.WarnSoft2; break;
                    default: fore = Theme.Muted; back = Theme.Hover; break;
                }
                Size bs = TextRenderer.MeasureText(row.Badge, Theme.Small, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                int bw = bs.Width + Ui.Px(16), bh = bs.Height + Ui.Px(6);
                var br = new Rectangle(right - bw, r.Y + (r.Height - bh) / 2, bw, bh);
                Theme.FillRound(g, br, bh / 2, back, row.BadgeMark == Mark.Info ? (Color?)Theme.Info : null);
                TextRenderer.DrawText(g, row.Badge, Theme.Small, br, fore,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                right = br.X - Ui.Px(10);
            }
            if (!string.IsNullOrEmpty(row.Note))
            {
                Color nc = row.NoteMark == Mark.Ok ? Theme.GoodText : row.NoteMark == Mark.Warn ? Theme.WarnText :
                           row.NoteMark == Mark.Fail ? Theme.BadText : Theme.Muted;
                Size ns = TextRenderer.MeasureText(row.Note, Theme.Small, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                int nw = Math.Min(ns.Width, Ui.Px(150));
                TextRenderer.DrawText(g, row.Note, Theme.Small, new Rectangle(right - nw, r.Y, nw, r.Height), nc,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                right -= nw + Ui.Px(12);
            }
            bool on = Enabled && !row.Dim;
            int th = TextRenderer.MeasureText("中", Theme.Strong).Height;
            int dh = string.IsNullOrEmpty(row.Detail) ? 0 : TextRenderer.MeasureText("中", Theme.Small).Height;
            int ty = r.Y + (r.Height - th - dh) / 2;
            TextRenderer.DrawText(g, row.Title, Theme.Strong, new Rectangle(x, ty, right - x, th), on ? Theme.Text : Theme.Faint,
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            if (dh > 0)
                TextRenderer.DrawText(g, row.Detail, Theme.Small, new Rectangle(x, ty + th, right - x, dh), on ? Theme.Muted : Theme.Faint,
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = IndexFromPoint(e.Location);
            if (i == _tipIndex) return;
            _tipIndex = i;
            if (i < 0 || i >= Items.Count) { _tip.SetToolTip(this, ""); return; }
            EntryRow row = RowOf(Items[i]);
            string tip = string.IsNullOrEmpty(row.Detail) ? row.Title : row.Title + "\n" + row.Detail;
            if (!string.IsNullOrEmpty(row.NoteTip ?? row.Note)) tip += "\n" + (row.NoteTip ?? row.Note);
            _tip.SetToolTip(this, tip);
        }

        protected override void OnSelectedIndexChanged(EventArgs e)
        {
            base.OnSelectedIndexChanged(e);
            Invalidate(); // the selected row's look spans the whole row
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// True when the wheel has nothing to scroll here: every row fits, or the list is
        /// already at the top (wheel up) or bottom (wheel down).
        /// </summary>
        bool WheelAtEdge(int delta)
        {
            if (ItemHeight <= 0) return true;
            int visible = Math.Max(1, ClientSize.Height / ItemHeight);
            if (Items.Count <= visible) return true;
            return delta > 0 ? TopIndex <= 0 : TopIndex + visible >= Items.Count;
        }

        protected override void WndProc(ref Message m)
        {
            // A list box keeps every wheel message, even with nothing to scroll, so the page
            // around it stops scrolling under the mouse. Hand it to the scrolling page instead.
            if (m.Msg == 0x020A) // WM_MOUSEWHEEL
            {
                int delta = (short)((long)m.WParam >> 16 & 0xFFFF);
                if (WheelAtEdge(delta))
                {
                    for (Control p = Parent; p != null; p = p.Parent)
                    {
                        var sc = p as ScrollableControl;
                        if (sc != null && sc.AutoScroll && sc.VerticalScroll.Visible)
                        {
                            SendMessage(p.Handle, m.Msg, m.WParam, m.LParam);
                            break;
                        }
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
            base.WndProc(ref m);
            if (m.Msg == 0x000F && Items.Count == 0 && !string.IsNullOrEmpty(EmptyText)) // WM_PAINT
            {
                using (Graphics g = CreateGraphics())
                    TextRenderer.DrawText(g, EmptyText, Theme.Body, ClientRectangle, Theme.Faint,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>A result mark, or a spinning ring while something runs.</summary>
    sealed class MarkBox : Painted
    {
        readonly Timer _timer = new Timer { Interval = 40 };
        Mark _mark = Mark.Wait;
        float _angle;

        public MarkBox()
        {
            _timer.Tick += (s, e) => { _angle = (_angle + 12) % 360; Invalidate(); };
        }

        public Mark Mark
        {
            get { return _mark; }
            set { _mark = value; Invalidate(); }
        }

        public bool Spin
        {
            get { return _timer.Enabled; }
            set { _timer.Enabled = value; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            ClearBack(g);
            var r = new Rectangle(0, 0, Width, Height);
            if (!Spin) { Marks.Draw(g, _mark, r); return; }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float w = Math.Max(2f, Width / 9f);
            var rf = new RectangleF(w, w, Width - w * 2, Height - w * 2);
            using (var track = new Pen(Theme.AccentSoft2, w)) g.DrawEllipse(track, rf);
            using (var pen = new Pen(Theme.Accent, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(pen, rf, _angle, 100);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>A thin bar: an animated stripe while busy, then a full bar in the result color.</summary>
    sealed class BusyBar : Painted
    {
        readonly Timer _timer = new Timer { Interval = 30 };
        float _pos;
        bool _busy;
        Color _done = Theme.Accent;

        public BusyBar()
        {
            Height = Ui.Px(3);
            _timer.Tick += (s, e) => { _pos += 0.012f; if (_pos > 1.3f) _pos = -0.3f; Invalidate(); };
        }

        public void Start() { _busy = true; _pos = -0.3f; _timer.Start(); Invalidate(); }
        public void Stop(Color color) { _busy = false; _done = color; _timer.Stop(); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(_busy ? Theme.AccentSoft2 : _done);
            if (!_busy) return;
            int w = Width / 3, x = (int)(_pos * Width);
            using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, x, 0, w, Height);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>The wizard's step list: done ✓, current (green), still to do (gray).</summary>
    sealed class Stepper : Painted
    {
        readonly string[] _steps;
        int _current;

        public Stepper(string[] steps)
        {
            _steps = steps;
            BackColor = Theme.Rail;
        }

        public int Current
        {
            get { return _current; }
            set { _current = value; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int d = Ui.Px(26), gap = Ui.Px(46), x = Ui.Px(20), y0 = Ui.Px(8);
            for (int i = 0; i < _steps.Length; i++)
            {
                int y = y0 + i * gap;
                if (i < _steps.Length - 1)
                    using (var pen = new Pen(i < _current ? Theme.Good : Theme.Border, Ui.Px(2)))
                        g.DrawLine(pen, x + d / 2f, y + d + Ui.Px(4), x + d / 2f, y + gap - Ui.Px(4));
                var c = new Rectangle(x, y, d, d);
                if (i == _current)
                    Theme.FillRound(g, new Rectangle(Ui.Px(10), y - Ui.Px(7), Width - Ui.Px(20), d + Ui.Px(14)), Ui.Px(Theme.RadiusMd), Theme.AccentSoft);
                if (i < _current) Marks.Draw(g, Mark.Ok, c);
                else if (i == _current)
                {
                    using (var b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, c);
                    TextRenderer.DrawText(g, (i + 1).ToString(), Theme.Strong, c, Theme.OnAccent,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
                else
                {
                    using (var pen = new Pen(Theme.BorderStrong, 1.5f)) g.DrawEllipse(pen, c.X + 1, c.Y + 1, d - 2, d - 2);
                    TextRenderer.DrawText(g, (i + 1).ToString(), Theme.Body, c, Theme.Muted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
                TextRenderer.DrawText(g, _steps[i], i == _current ? Theme.Strong : Theme.Body,
                    new Rectangle(x + d + Ui.Px(12), y, Width - x - d - Ui.Px(16), d),
                    i == _current ? Theme.GoodText : i < _current ? Theme.Text2 : Theme.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
        }
    }

    /// <summary>Menus in the Theme look: dark card, rounded highlight, quiet separators.</summary>
    sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        sealed class Colors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Theme.Surface; } }
            public override Color ImageMarginGradientBegin { get { return Theme.Surface; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.Surface; } }
            public override Color ImageMarginGradientEnd { get { return Theme.Surface; } }
            public override Color MenuBorder { get { return Theme.BorderStrong; } }
            public override Color MenuItemBorder { get { return Color.Transparent; } }
            public override Color MenuItemSelected { get { return Theme.Hover; } }
            public override Color SeparatorDark { get { return Theme.Border; } }
            public override Color SeparatorLight { get { return Theme.Surface; } }
        }

        public MenuRenderer() : base(new Colors()) { RoundedEdges = false; }

        public static void Apply(ToolStrip menu)
        {
            menu.Renderer = new MenuRenderer();
            menu.Font = Ui.Font;
            menu.BackColor = Theme.Surface;
            menu.Padding = Ui.Pad(4, 6, 4, 6);
        }

        public static void Item(ToolStripItem item)
        {
            item.Padding = Ui.Pad(4, 5, 4, 5);
            var mi = item as ToolStripMenuItem;
            if (mi != null)
                foreach (ToolStripItem child in mi.DropDownItems) Item(child);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var r = new Rectangle(Ui.Px(4), 0, e.Item.Width - Ui.Px(8), e.Item.Height);
            Theme.FillRound(e.Graphics, r, Ui.Px(5), Theme.Hover);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Faint;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.Muted;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawLine(pen, Ui.Px(12), y, e.Item.Width - Ui.Px(12), y);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle r = e.ImageRectangle;
            r.Inflate(Ui.Px(1), Ui.Px(1));
            Marks.Draw(e.Graphics, Mark.Ok, r);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
    }
}
