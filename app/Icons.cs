// Shield icons, drawn at runtime for the tray and once by make_icon.ps1 for the exe.
// Keep this file C# 5 compatible: make_icon.ps1 compiles it with Windows
// PowerShell 5.1's Add-Type (no => members, no $"" strings, no ?.).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace ClashGuard
{
    public enum Glyph { None, Check, Bang, Dash }

    public static class Icons
    {
        public static readonly Color Brand = Color.FromArgb(37, 99, 235);
        public static readonly Color Green = Color.FromArgb(22, 163, 74);
        public static readonly Color Amber = Color.FromArgb(217, 119, 6);
        public static readonly Color Red = Color.FromArgb(220, 38, 38);
        public static readonly Color Gray = Color.FromArgb(115, 115, 115);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool DestroyIcon(IntPtr hIcon);

        static readonly Dictionary<string, Icon> Cache = new Dictionary<string, Icon>();

        static GraphicsPath Shield(float s)
        {
            var p = new GraphicsPath();
            float l = s * 0.12f, r = s * 0.88f, top = s * 0.06f, shoulder = s * 0.20f, mid = s * 0.50f, bottom = s * 0.96f;
            p.AddLine(s * 0.5f, top, r, shoulder);
            p.AddLine(r, shoulder, r, mid);
            p.AddBezier(r, mid, r, s * 0.76f, s * 0.70f, s * 0.88f, s * 0.5f, bottom);
            p.AddBezier(s * 0.5f, bottom, s * 0.30f, s * 0.88f, l, s * 0.76f, l, mid);
            p.AddLine(l, mid, l, shoulder);
            p.CloseFigure();
            return p;
        }

        public static Bitmap Draw(Color fill, Glyph glyph, int size)
        {
            var b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                float s = size;
                using (GraphicsPath path = Shield(s))
                using (var brush = new SolidBrush(fill))
                {
                    g.FillPath(brush, path);
                }
                float w = Math.Max(1.6f, s * 0.11f);
                using (var pen = new Pen(Color.White, w))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    switch (glyph)
                    {
                        case Glyph.Check:
                            g.DrawLines(pen, new[]
                            {
                                new PointF(s * 0.31f, s * 0.50f),
                                new PointF(s * 0.45f, s * 0.64f),
                                new PointF(s * 0.70f, s * 0.36f),
                            });
                            break;
                        case Glyph.Bang:
                            g.DrawLine(pen, s * 0.5f, s * 0.27f, s * 0.5f, s * 0.53f);
                            float d = w * 1.05f;
                            using (var wb = new SolidBrush(Color.White))
                            {
                                g.FillEllipse(wb, s * 0.5f - d / 2, s * 0.70f - d / 2, d, d);
                            }
                            break;
                        case Glyph.Dash:
                            g.DrawLine(pen, s * 0.33f, s * 0.50f, s * 0.67f, s * 0.50f);
                            break;
                    }
                }
            }
            return b;
        }

        /// <summary>Cached icon; never dispose the result.</summary>
        public static Icon Get(Color fill, Glyph glyph, int size)
        {
            string key = fill.ToArgb() + "/" + glyph + "/" + size;
            Icon ic;
            if (Cache.TryGetValue(key, out ic)) return ic;
            using (Bitmap b = Draw(fill, glyph, size))
            {
                IntPtr h = b.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(h))
                    {
                        ic = (Icon)tmp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(h);
                }
            }
            Cache[key] = ic;
            return ic;
        }

        /// <summary>Write a multi-size .ico (PNG entries) for the exe.</summary>
        public static void WriteIco(string path)
        {
            WriteIco(path, Brand, Glyph.Check);
        }

        /// <summary>The same in another color and glyph (the 「恢复网络」 shortcut's icon).</summary>
        public static void WriteIco(string path, Color fill, Glyph glyph)
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
            var pngs = new List<byte[]>();
            foreach (int sz in sizes)
            {
                using (Bitmap b = Draw(fill, glyph, sz))
                using (var ms = new MemoryStream())
                {
                    b.Save(ms, ImageFormat.Png);
                    pngs.Add(ms.ToArray());
                }
            }
            using (FileStream fs = File.Create(path))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((short)0);
                w.Write((short)1);
                w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    byte dim = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
                    w.Write(dim);
                    w.Write(dim);
                    w.Write((byte)0);
                    w.Write((byte)0);
                    w.Write((short)1);
                    w.Write((short)32);
                    w.Write(pngs[i].Length);
                    w.Write(offset);
                    offset += pngs[i].Length;
                }
                foreach (byte[] png in pngs) w.Write(png);
            }
        }
    }
}
