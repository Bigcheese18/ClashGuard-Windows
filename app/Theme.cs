using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ClashGuard
{
    /// <summary>
    /// The look shared by every window: a dark "shield" style (deep navy window, slate
    /// cards with rounded corners, one green accent that also means connected and safe,
    /// amber and red for trouble, sky blue for information), fonts, and an icon font.
    /// Every color in the app comes from here; nothing outside mixes with white or black.
    /// </summary>
    static class Theme
    {
        // surfaces, darkest first: the chrome (side bars, headers, footers), the window, cards, and the steps above them
        public static readonly Color Rail = Color.FromArgb(10, 16, 31);         // #0A101F
        public static readonly Color Bg = Color.FromArgb(15, 23, 42);           // #0F172A
        public static readonly Color Surface = Color.FromArgb(25, 33, 52);      // #192134
        public static readonly Color Border = Color.FromArgb(44, 55, 77);
        public static readonly Color BorderStrong = Color.FromArgb(64, 78, 104);
        public static readonly Color Hover = Color.FromArgb(34, 45, 67);
        public static readonly Color Pressed = Color.FromArgb(44, 57, 82);
        public static readonly Color Disabled = Color.FromArgb(21, 29, 47);     // a disabled control's fill

        // text (all at least 4.5:1 on Surface except Faint, which is for disabled and hints)
        public static readonly Color Text = Color.FromArgb(241, 245, 249);      // #F1F5F9
        public static readonly Color Text2 = Color.FromArgb(203, 213, 225);     // secondary text that must stay readable
        public static readonly Color Muted = Color.FromArgb(148, 163, 184);     // #94A3B8
        public static readonly Color Faint = Color.FromArgb(118, 133, 156);

        // accent and states
        public static readonly Color Accent = Color.FromArgb(34, 197, 94);      // #22C55E, "connected green"
        public static readonly Color AccentHover = Color.FromArgb(74, 222, 128);
        public static readonly Color AccentPressed = Color.FromArgb(22, 163, 74);
        public static readonly Color OnAccent = Bg;                             // text and marks on a filled color
        public static readonly Color AccentSoft = Tint(Accent, 0.88f);
        public static readonly Color AccentSoft2 = Tint(Accent, 0.78f);
        public static readonly Color Good = Accent;
        public static readonly Color GoodText = Color.FromArgb(74, 222, 128);
        public static readonly Color GoodSoft = AccentSoft;
        public static readonly Color GoodSoft2 = AccentSoft2;
        public static readonly Color Warn = Color.FromArgb(245, 158, 11);
        public static readonly Color WarnText = Color.FromArgb(251, 191, 36);
        public static readonly Color WarnSoft = Tint(Warn, 0.88f);
        public static readonly Color WarnSoft2 = Tint(Warn, 0.8f);
        public static readonly Color Bad = Color.FromArgb(239, 68, 68);
        public static readonly Color BadText = Color.FromArgb(248, 113, 113);
        public static readonly Color BadSoft = Tint(Bad, 0.88f);
        public static readonly Color BadSoft2 = Tint(Bad, 0.8f);
        public static readonly Color Info = Color.FromArgb(56, 189, 248);       // #38BDF8: jump hops, notes
        public static readonly Color InfoSoft = Tint(Info, 0.88f);
        public static readonly Color InfoSoft2 = Tint(Info, 0.8f);

        /// <summary><paramref name="c"/> faded toward the card color by <paramref name="t"/> (1 = the card).</summary>
        public static Color Tint(Color c, float t) { return Mix(c, Color.FromArgb(25, 33, 52), t); }

        // radius scale: controls (buttons, inputs, pills' minimum), cards, the hero
        public const int RadiusSm = 6, RadiusMd = 10, RadiusLg = 12;

        // fonts
        public static readonly Font Body = Ui.Font;
        public static readonly Font Strong = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        public static readonly Font Small = new Font("Microsoft YaHei UI", 8.25f);
        public static readonly Font H2 = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
        public static readonly Font Title = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold);
        public static readonly Font Display = new Font("Microsoft YaHei UI", 20f, FontStyle.Bold);   // the overview's verdict
        public static readonly Font Stat = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold);
        // Figures (scores, IPs) in a narrow technical face: Bahnschrift (Windows 10+), else Segoe UI Semibold.
        // Latin only (no CJK fallback is promised): use Stat for anything else.
        public static readonly Font Numeral = FirstFont(25f, FontStyle.Regular, "Bahnschrift SemiBold", "Segoe UI Semibold");
        public static readonly Font NumeralSmall = FirstFont(11f, FontStyle.Regular, "Bahnschrift", "Segoe UI");
        public static readonly Font Mono = new Font("Consolas", 9.5f);

        /// <summary>The first installed family of <paramref name="families"/> (GDI+ quietly substitutes a missing one).</summary>
        static Font FirstFont(float size, FontStyle style, params string[] families)
        {
            foreach (string name in families)
            {
                var f = new Font(name, size, style);
                if (string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) return f;
                f.Dispose();
            }
            return new Font("Microsoft YaHei UI", size, style | FontStyle.Bold);
        }

        /// <summary>True when every character is plain ASCII (safe for <see cref="Numeral"/>).</summary>
        public static bool IsAscii(string s)
        {
            foreach (char c in s ?? "") if (c > 126) return false;
            return true;
        }

        [DllImport("user32.dll")]
        static extern bool SystemParametersInfo(int action, int param, ref bool value, int winIni);

        /// <summary>False when the user turned animations off (Settings → Accessibility → Animation effects).</summary>
        public static bool Animations
        {
            get
            {
                bool on = true;
                try { SystemParametersInfo(0x1042, 0, ref on, 0); } catch { } // SPI_GETCLIENTAREAANIMATION
                return on;
            }
        }

        // ------------------------------------------------------------ icon font

        // Segoe Fluent Icons (Windows 11) and Segoe MDL2 Assets (Windows 10) share these code points.
        public const char GlyphRefresh = '', GlyphSettings = '', GlyphHelp = '', GlyphShield = '',
            GlyphNetwork = '', GlyphCheck = '', GlyphCancel = '', GlyphAdd = '', GlyphDelete = '',
            GlyphOpen = '', GlyphFolder = '', GlyphMore = '', GlyphDown = '', GlyphRight = '',
            GlyphPower = '', GlyphRepair = '', GlyphSwitch = '', GlyphWarning = '', GlyphInfo = '',
            GlyphPackage = '', GlyphTasks = '', GlyphHome = '', GlyphUndo = '', GlyphSave = '',
            GlyphRocket = '', GlyphLink = '', GlyphLog = '', GlyphPlay = '', GlyphExit = '',
            GlyphHistory = '', GlyphPin = '', GlyphGlobe = '', GlyphServer = '', GlyphSpeed = '',
            GlyphView = '', GlyphHide = '',
            GlyphChat = '', GlyphDashboard = '', GlyphDiagnostic = '\uE9D9', GlyphPc = '\uE7F8', GlyphLock = '\uE72E', GlyphPin2 = '\uE707',
            GlyphDownload = '\uE896', GlyphPause = '\uE769';

        static Font _iconFont;
        static bool _iconFontChecked;

        /// <summary>The icon font at <paramref name="size"/> points, or null when neither icon font is installed.</summary>
        public static Font IconFont(float size)
        {
            string family = IconFamily;
            return family == null ? null : new Font(family, size);
        }

        static string _iconFamily;

        public static string IconFamily
        {
            get
            {
                if (!_iconFontChecked)
                {
                    _iconFontChecked = true;
                    using (var fonts = new InstalledFontCollection())
                    {
                        var names = new HashSet<string>();
                        foreach (FontFamily f in fonts.Families) names.Add(f.Name);
                        if (names.Contains("Segoe Fluent Icons")) _iconFamily = "Segoe Fluent Icons";
                        else if (names.Contains("Segoe MDL2 Assets")) _iconFamily = "Segoe MDL2 Assets";
                    }
                }
                return _iconFamily;
            }
        }

        /// <summary>Shared small icon font (10.5pt); null without an icon font.</summary>
        public static Font Icon
        {
            get { if (_iconFont == null && IconFamily != null) _iconFont = new Font(IconFamily, 10.5f); return _iconFont; }
        }

        static readonly Dictionary<string, Bitmap> GlyphCache = new Dictionary<string, Bitmap>();

        /// <summary>A glyph as a bitmap (for menus); null without an icon font. Cached; never dispose.</summary>
        public static Bitmap GlyphBitmap(char glyph, Color color, int px)
        {
            if (IconFamily == null) return null;
            string key = (int)glyph + "/" + color.ToArgb() + "/" + px;
            Bitmap b;
            if (GlyphCache.TryGetValue(key, out b)) return b;
            b = new Bitmap(px, px);
            using (Graphics g = Graphics.FromImage(b))
            using (var f = new Font(IconFamily, px * 0.62f, GraphicsUnit.Pixel))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                using (var br = new SolidBrush(color))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString(glyph.ToString(), f, br, new RectangleF(0, 0, px, px + 1), sf);
                }
            }
            GlyphCache[key] = b;
            return b;
        }

        /// <summary>Draws a glyph centered in <paramref name="r"/>; does nothing without an icon font.</summary>
        public static void DrawGlyph(Graphics g, char glyph, Font font, Color color, Rectangle r)
        {
            if (font == null) return;
            TextRenderer.DrawText(g, glyph.ToString(), font, r, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }

        // ------------------------------------------------------------ drawing helpers

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Fills (and optionally strokes) a rounded rectangle, antialiased, inside <paramref name="r"/>.</summary>
        public static void FillRound(Graphics g, Rectangle r, int radius, Color fill, Color? border = null, float borderWidth = 1f)
        {
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float inset = border.HasValue ? borderWidth / 2f : 0f;
            var rf = new RectangleF(r.X + inset, r.Y + inset, r.Width - 1 - inset * 2 + (border.HasValue ? 0 : 1), r.Height - 1 - inset * 2 + (border.HasValue ? 0 : 1));
            using (GraphicsPath path = Round(rf, radius))
            {
                if (fill.A > 0) using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                if (border.HasValue) using (var pen = new Pen(border.Value, borderWidth)) g.DrawPath(pen, path);
            }
            g.SmoothingMode = old;
        }

        /// <summary>The first opaque background up the parent chain.</summary>
        public static Color BackOf(Control c)
        {
            for (Control p = c; p != null; p = p.Parent)
                if (p.BackColor.A == 255) return p.BackColor;
            return Bg;
        }

        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        /// <summary>Foreground / soft background for a result: true good, false bad, null neutral.</summary>
        public static Color StateColor(bool? ok) { return ok == true ? Good : ok == false ? Bad : Muted; }

        // ------------------------------------------------------------ windows

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        /// <summary>
        /// Window basics for every form: theme colors and font, the shield icon, a dark title
        /// bar (Windows 10 20H1 and later), and on Windows 11 a caption the same color as the
        /// window's header.
        /// </summary>
        public static void Window(Form f, Color? caption = null)
        {
            f.Font = Ui.Font;
            f.BackColor = Bg;
            f.ForeColor = Text;
            f.Icon = Icons.Get(Accent, Glyph.Check, 32);
            Color cap = caption ?? Rail;
            f.HandleCreated += (s, e) =>
            {
                try
                {
                    int dark = 1; // DWMWA_USE_IMMERSIVE_DARK_MODE (19 before Windows 10 20H1)
                    if (DwmSetWindowAttribute(f.Handle, 20, ref dark, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref dark, 4);
                    int corner = 2; // DWMWCP_ROUND
                    DwmSetWindowAttribute(f.Handle, 33, ref corner, 4);
                    int color = cap.R | (cap.G << 8) | (cap.B << 16); // COLORREF
                    DwmSetWindowAttribute(f.Handle, 35, ref color, 4);
                    int text = Text.R | (Text.G << 8) | (Text.B << 16);
                    DwmSetWindowAttribute(f.Handle, 36, ref text, 4); // DWMWA_TEXT_COLOR
                }
                catch { }
            };
        }

        /// <summary>Dark scroll bars for a scrolling control (the system's dark Explorer theme; ignored where missing).</summary>
        public static void DarkScroll(Control c)
        {
            EventHandler set = (s, e) => { try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { } };
            if (c.IsHandleCreated) set(c, EventArgs.Empty);
            c.HandleCreated += set;
        }

        /// <summary>Tooltips drawn in the theme: a raised dark card with light text.</summary>
        public static void Tips(ToolTip t)
        {
            t.OwnerDraw = true;
            t.BackColor = Pressed;
            t.ForeColor = Text;
            t.Draw += (s, e) =>
            {
                using (var b = new SolidBrush(Pressed)) e.Graphics.FillRectangle(b, e.Bounds);
                using (var pen = new Pen(BorderStrong)) e.Graphics.DrawRectangle(pen, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
                TextRenderer.DrawText(e.Graphics, e.ToolTipText, Small, e.Bounds, Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            };
            t.Popup += (s, e) =>
            {
                string tip = e.AssociatedControl != null ? t.GetToolTip(e.AssociatedControl) : null;
                if (string.IsNullOrEmpty(tip)) return; // shown with ToolTip.Show: keep the system's size
                Size sz = TextRenderer.MeasureText(tip, Small, new Size(Ui.Px(360), int.MaxValue), TextFormatFlags.WordBreak);
                e.ToolTipSize = new Size(sz.Width + Ui.Px(16), sz.Height + Ui.Px(10));
            };
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        /// <summary>Gray placeholder text in an empty single-line text box.</summary>
        public static void Cue(TextBox tb, string text)
        {
            EventHandler set = (s, e) => { try { SendMessage(tb.Handle, 0x1501, (IntPtr)1, text); } catch { } };
            if (tb.IsHandleCreated) set(tb, EventArgs.Empty);
            tb.HandleCreated += set;
        }
    }
}
