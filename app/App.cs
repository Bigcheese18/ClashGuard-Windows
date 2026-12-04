using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

namespace ClashGuard
{
    static class App
    {
        public static readonly string Version = GetVersion();

        static string GetVersion()
        {
            Version v = Assembly.GetExecutingAssembly().GetName().Version;
            return v.Major + "." + v.Minor + "." + v.Build;
        }

        static readonly object LogLock = new object();

        public static string LogPath { get { return Path.Combine(Paths.DataDir, "app.log"); } }

        /// <summary>Small local log for the tray itself (scripts keep their own logs).</summary>
        public static void Log(string message)
        {
            try
            {
                lock (LogLock)
                {
                    string p = LogPath;
                    var fi = new FileInfo(p);
                    if (fi.Exists && fi.Length > 1024 * 1024)
                    {
                        File.Copy(p, p + ".old", true);
                        File.WriteAllText(p, "", new UTF8Encoding(false));
                    }
                    File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine,
                        new UTF8Encoding(false));
                }
            }
            catch { }
        }
    }

    /// <summary>Fonts and DPI scaling for the code-built forms.</summary>
    static class Ui
    {
        static float _scale = -1;

        public static float Scale
        {
            get
            {
                if (_scale < 0)
                {
                    // CLASHGUARD_SCALE (previews): lay out as at another display scaling, 1 = 100%. Only what is sized in
                    // pixels follows it; fonts are in points and keep the real scaling, so text can look too big or small for its room.
                    float f;
                    string s = Environment.GetEnvironmentVariable("CLASHGUARD_SCALE");
                    if (s != null && float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f) && f > 0) _scale = f;
                    else using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) _scale = g.DpiX / 96f;
                }
                return _scale;
            }
        }

        public static int Px(int v) { return (int)Math.Round(v * Scale); }
        public static Size Size(int w, int h) { return new Size(Px(w), Px(h)); }
        public static Padding Pad(int l, int t, int r, int b) { return new Padding(Px(l), Px(t), Px(r), Px(b)); }

        public static readonly Font Font = new Font("Microsoft YaHei UI", 9f);
        public static readonly Font Bold = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
        public static readonly Font Big = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);

        /// <summary>A label that wraps at <paramref name="width"/>.</summary>
        public static Label Text(string text, int width, Color color, Padding margin, Font font = null)
        {
            return new Label
            {
                Text = text, AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = color, Margin = margin,
                Font = font ?? Font, UseMnemonic = false,
            };
        }
    }
}
