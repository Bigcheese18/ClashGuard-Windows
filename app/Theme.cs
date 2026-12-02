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
    /// The look shared by every window: a light Windows 11 style (gray window, white
    /// cards with rounded corners, one blue accent), fonts, and an icon font for glyphs.
    /// </summary>
    static class Theme
    {
        // surfaces
        public static readonly Color Bg = Color.FromArgb(243, 244, 246);
        public static readonly Color Surface = Color.White;
        public static readonly Color Border = Color.FromArgb(229, 231, 235);
        public static readonly Color BorderStrong = Color.FromArgb(209, 213, 219);
        public static readonly Color Hover = Color.FromArgb(243, 244, 246);
        public static readonly Color Pressed = Color.FromArgb(229, 231, 235);

        // text
        public static readonly Color Text = Color.FromArgb(17, 24, 39);
        public static readonly Color Muted = Color.FromArgb(107, 114, 128);
        public static readonly Color Faint = Color.FromArgb(156, 163, 175);
        public static readonly Color Text2 = Color.FromArgb(55, 65, 81); // secondary text that must stay readable

        // accent and states
        public static readonly Color Accent = Icons.Brand;
        public static readonly Color AccentHover = Color.FromArgb(29, 78, 216);
        public static readonly Color AccentPressed = Color.FromArgb(30, 64, 175);
        public static readonly Color AccentSoft = Color.FromArgb(239, 246, 255);
        public static readonly Color AccentSoft2 = Color.FromArgb(219, 234, 254);
        public static readonly Color Good = Icons.Green;
        public static readonly Color GoodSoft = Color.FromArgb(240, 253, 244);
        public static readonly Color GoodSoft2 = Color.FromArgb(220, 252, 231);
        public static readonly Color Warn = Icons.Amber;
        public static readonly Color WarnText = Color.FromArgb(146, 64, 14);
        public static readonly Color WarnSoft = Color.FromArgb(255, 251, 235);
        public static readonly Color WarnSoft2 = Color.FromArgb(254, 243, 199);
        public static readonly Color Bad = Icons.Red;
        public static readonly Color BadSoft = Color.FromArgb(254, 242, 242);
        public static readonly Color BadSoft2 = Color.FromArgb(254, 226, 226);

        // fonts
        public static readonly Font Body = Ui.Font;
        public static readonly Font Strong = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        public static readonly Font Small = new Font("Microsoft YaHei UI", 8.25f);
        public static readonly Font H2 = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
        public static readonly Font Title = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold);
        public static readonly Font Stat = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold);
        public static readonly Font Mono = new Font("Consolas", 9.5f);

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
            GlyphChat = '', GlyphDashboard = '', GlyphDiagnostic = '\uE9D9';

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

        /// <summary>
        /// Window basics for every form: theme colors and font, the shield icon, and on
        /// Windows 11 a title bar the same white as the window's header (ignored on Windows 10).
        /// </summary>
        public static void Window(Form f, Color? caption = null)
        {
            f.Font = Ui.Font;
            f.BackColor = Bg;
            f.ForeColor = Text;
            f.Icon = Icons.Get(Icons.Brand, Glyph.Check, 32);
            Color cap = caption ?? Surface;
            f.HandleCreated += (s, e) =>
            {
                try
                {
                    int corner = 2; // DWMWCP_ROUND
                    DwmSetWindowAttribute(f.Handle, 33, ref corner, 4);
                    int color = cap.R | (cap.G << 8) | (cap.B << 16); // COLORREF
                    DwmSetWindowAttribute(f.Handle, 35, ref color, 4);
                }
                catch { }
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
