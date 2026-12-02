using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ClashGuard
{
    // The main window's own pieces: the side bar and its items, the status banner, the
    // three sites' scores under it and the "who sees what" rows.

    /// <summary>The white bar down the left of the main window, with a line on its right edge.</summary>
    sealed class SideBar : Panel
    {
        public SideBar()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Theme.Surface;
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
            if (fill.A > 0) Theme.FillRound(g, ClientRectangle, Ui.Px(8), fill);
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

    /// <summary>The verdict card: tinted by the result, fading to white on the right.</summary>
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
            using (GraphicsPath path = Theme.Round(rf, Ui.Px(12)))
            using (var b = new LinearGradientBrush(new Rectangle(0, 0, Width, Height), Tint, Theme.Surface, LinearGradientMode.Horizontal))
            using (var pen = new Pen(BorderColor))
            {
                var blend = new Blend { Positions = new[] { 0f, 0.45f, 1f }, Factors = new[] { 0f, 0.35f, 1f } };
                b.Blend = blend;
                g.FillPath(b, path);
                g.DrawPath(pen, path);
            }
            g.SmoothingMode = old;
        }
    }

    /// <summary>
    /// A figure under the banner: a glyph and a label, the value in large type (colored by
    /// the result), an optional 0-100 bar, and one gray line saying where it came from.
    /// With <see cref="Link"/> set it is a button too (it opens the site's page).
    /// </summary>
    sealed class StatTile : Card
    {
        public char Glyph;
        public string Label = "", Value = "—", Suffix = "", Caption = "";
        public Color ValueColor = Theme.Faint;
        public Color Tint = Theme.Accent;
        public int Score = -1;          // 0-100 draws the bar (low green, high red)
        public bool HigherIsBetter;     // the bar the other way round (high green)
        string _link;
        bool _hot;

        public StatTile(char glyph, string label, int width)
        {
            Glyph = glyph;
            Label = label;
            Width = width;
            Height = Ui.Px(128);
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
            Color b = BorderColor;
            if (_link != null && _hot) BorderColor = Theme.Mix(Tint, Color.White, 0.4f);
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
            int pad = Ui.Px(16), box = Ui.Px(28);
            int w = Width - pad * 2;

            // glyph and label
            var ib = new Rectangle(pad, pad, box, box);
            Theme.FillRound(g, ib, Ui.Px(7), Theme.Mix(Tint, Color.White, 0.88f));
            using (Font f = Theme.IconFont(10.5f)) Theme.DrawGlyph(g, Glyph, f, Tint, ib);
            int lx = ib.Right + Ui.Px(10);
            int lw = Width - lx - pad;
            if (_link != null)
            {
                const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
                // In a narrow tile the label keeps its room: the link shrinks to its arrow.
                string link = _link + " ›";
                Size ls = TextRenderer.MeasureText(g, link, Theme.Small, new Size(int.MaxValue, int.MaxValue), one);
                int need = TextRenderer.MeasureText(g, Label, Theme.Body, new Size(int.MaxValue, int.MaxValue), one).Width;
                if (lw - ls.Width - Ui.Px(6) < need)
                {
                    link = "›";
                    ls = TextRenderer.MeasureText(g, link, Theme.Small, new Size(int.MaxValue, int.MaxValue), one);
                }
                TextRenderer.DrawText(g, link, Theme.Small, new Rectangle(Width - pad - ls.Width, ib.Y, ls.Width + 1, box),
                    _hot ? Theme.Accent : Theme.Faint, TextFormatFlags.VerticalCenter | one);
                lw -= ls.Width + Ui.Px(6);
            }
            TextRenderer.DrawText(g, Label, Theme.Body, new Rectangle(lx, ib.Y, Math.Max(0, lw), box), Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            // value and suffix
            int vy = ib.Bottom + Ui.Px(8);
            Size vs = TextRenderer.MeasureText(g, Value, Theme.Stat, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            int vw = Math.Min(vs.Width, w);
            TextRenderer.DrawText(g, Value, Theme.Stat, new Rectangle(pad, vy, vw + 2, vs.Height), ValueColor,
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (Suffix.Length > 0 && vw < w)
            {
                Size ss = TextRenderer.MeasureText(g, Suffix, Theme.Body, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, Suffix, Theme.Body, new Rectangle(pad + vw + Ui.Px(4), vy + vs.Height - ss.Height - Ui.Px(3), w - vw - Ui.Px(4), ss.Height), Theme.Muted,
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }

            // caption at the bottom
            int ch = TextRenderer.MeasureText("中", Theme.Small).Height;
            int cy = Height - pad - ch;
            TextRenderer.DrawText(g, Caption, Theme.Small, new Rectangle(pad, cy, w, ch), Theme.Muted,
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            // the score bar between the value and the caption
            if (Score >= 0)
            {
                int bh = Ui.Px(6);
                int by = cy - Ui.Px(8) - bh;
                var track = new Rectangle(pad, by, w, bh);
                SmoothingMode old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath path = Theme.Round(new RectangleF(track.X, track.Y, track.Width, track.Height), bh / 2f))
                using (var b = new LinearGradientBrush(track, Theme.GoodSoft2, Theme.BadSoft2, LinearGradientMode.Horizontal))
                {
                    Color good = Theme.Mix(Theme.Good, Color.White, 0.55f), bad = Theme.Mix(Theme.Bad, Color.White, 0.5f);
                    var cb = new ColorBlend
                    {
                        Colors = new[] { HigherIsBetter ? bad : good, Theme.Mix(Theme.Warn, Color.White, 0.5f), HigherIsBetter ? good : bad },
                        Positions = new[] { 0f, 0.5f, 1f },
                    };
                    b.InterpolationColors = cb;
                    g.FillPath(b, path);
                }
                // the marker: a white dot ringed in the value's color
                int d = Ui.Px(12);
                float mx = track.X + (track.Width - d) * Math.Max(0, Math.Min(100, Score)) / 100f;
                var dot = new RectangleF(mx, track.Y + (bh - d) / 2f, d, d);
                using (var wb = new SolidBrush(Color.White)) g.FillEllipse(wb, dot);
                using (var pen = new Pen(ValueColor, Ui.Px(2) > 2 ? 2.5f : 2f)) g.DrawEllipse(pen, dot.X + 1, dot.Y + 1, dot.Width - 2, dot.Height - 2);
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
            Value.Set(Mark.Wait, "检查中…");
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
