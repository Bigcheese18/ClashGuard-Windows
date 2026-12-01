using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace ClashGuard
{
    /// <summary>
    /// Screenshots of the windows with sample data, for checking the layout:
    /// nothing runs, nothing is written, and the windows open off screen.
    /// </summary>
    static class Previews
    {
        /// <summary>Opens <paramref name="f"/> off screen, renders it to <paramref name="png"/>, closes it.</summary>
        public static int Shot(Form f, string png, Action afterShow = null)
        {
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-20000, -20000);
            f.ShowInTaskbar = false;
            f.Show();
            Application.DoEvents();
            if (afterShow != null) afterShow();
            for (int i = 0; i < 3; i++) Application.DoEvents();
            // The window's content only (the title bar renders in an old style off screen), framed.
            Point origin = f.PointToScreen(Point.Empty);
            var client = new Rectangle(origin.X - f.Left, origin.Y - f.Top, f.ClientSize.Width, f.ClientSize.Height);
            using (var whole = new Bitmap(f.Width, f.Height))
            using (var bmp = new Bitmap(client.Width, client.Height))
            {
                f.DrawToBitmap(whole, new Rectangle(0, 0, f.Width, f.Height));
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.DrawImage(whole, new Rectangle(0, 0, client.Width, client.Height), client, GraphicsUnit.Pixel);
                    using (var pen = new Pen(Theme.BorderStrong)) g.DrawRectangle(pen, 0, 0, client.Width - 1, client.Height - 1);
                }
                bmp.Save(png, ImageFormat.Png);
            }
            f.Dispose();
            return 0;
        }

        /// <summary>ClashGuard.exe --preview-status &lt;png&gt; [good|off|bad|new|leak|restricted|ipchange|short]</summary>
        public static int Status(string png, string state)
        {
            var l = new LocalState
            {
                Time = DateTime.Now, Deployed = true, RestoreAvailable = true, FirewallBlock = true, GuardRules = 12,
                FirewallDetail = "Block", TunUp = true, ServiceInstalled = true, ServiceRunning = true, ClientRunning = true,
                WatchdogLast = DateTime.Now.AddSeconds(-40), OtherOutboundAllow = 0,
            };
            var x = new ExitState
            {
                Time = DateTime.Now,
                Domestic = new ExitInfo { Ok = true, Ip = "198.51.100.23", Where = "中国 上海 电信", Country = "CN" },
                Overseas = new ExitInfo { Ok = true, Ip = "203.0.113.45", Where = "美国 加州 洛杉矶 · Example ISP", Country = "US" },
            };
            int streak = 0;
            switch (state)
            {
                case "off": l.OffFlag = true; l.FirewallBlock = false; break;
                case "new": l.Deployed = false; l.RestoreAvailable = false; l.FirewallBlock = false; l.WatchdogLast = null; break;
                case "bad": x.Overseas = new ExitInfo { Ok = false, Error = "超时" }; streak = 2; l.TunUp = false; break;
                case "leak": x.Overseas = new ExitInfo { Ok = true, Ip = "198.51.100.23", Where = "中国 上海 电信", Country = "CN" }; break;
            }
            Verdict v = Probe.Evaluate(l, x, streak);
            if (state == "short") StatusForm.TestScreenHeight = Ui.Px(600); // a screen too short for the window: it scrolls
            var f = new StatusForm(null);
            string notice = state == "ipchange"
                ? "14:05 海外出口 IP 变了：203.0.113.12（US）→ 203.0.113.45（US）\n不是你切换的话，先别登录重要账号：可能是住宅服务商换了 IP，或者在 Clash Verge 里选了别的节点。"
                : null;
            f.Render(l, x, v, false, state == "restricted", notice);
            return Shot(f, png);
        }

        /// <summary>ClashGuard.exe --preview-run &lt;png&gt; [running|pass|fail|off]</summary>
        public static int Runner(string png, string state)
        {
            return Shot(RunnerForm.Preview(state), png);
        }

        /// <summary>ClashGuard.exe --preview-menu &lt;png&gt;: the tray menu items on a white strip.</summary>
        public static int Menu(string png)
        {
            var strip = new ContextMenuStrip();
            MenuRenderer.Apply(strip);
            foreach (string t in new[] { "保护中", "-", "打开主界面", "管理节点（换住宅 / 加跳板）…", "立即检查", "-", "关闭断网保护（临时）…", "运行验收 1-8", "-", "更多", "断网了怎么办？", "退出 ClashGuard" })
            {
                if (t == "-") { strip.Items.Add(new ToolStripSeparator()); continue; }
                var mi = new ToolStripMenuItem(t) { Image = Theme.GlyphBitmap(Theme.GlyphHome, Theme.Muted, Ui.Px(16)) };
                if (t == "更多") mi.DropDownItems.Add("x");
                strip.Items.Add(mi);
                MenuRenderer.Item(mi);
            }
            strip.Items[2].Select();
            var host = new Form { FormBorderStyle = FormBorderStyle.None, BackColor = Color.White };
            strip.Show(new Point(-20000, -20000));
            Application.DoEvents();
            using (var bmp = new Bitmap(strip.Width, strip.Height))
            {
                strip.DrawToBitmap(bmp, new Rectangle(0, 0, strip.Width, strip.Height));
                bmp.Save(png, ImageFormat.Png);
            }
            strip.Close();
            host.Dispose();
            return 0;
        }

        /// <summary>ClashGuard.exe --preview-glyphs &lt;png&gt;: the icon font code points in use.</summary>
        public static int Glyphs(string png)
        {
            char[] glyphs =
            {
                Theme.GlyphRefresh, Theme.GlyphSettings, Theme.GlyphHelp, Theme.GlyphShield, Theme.GlyphNetwork, Theme.GlyphCheck,
                Theme.GlyphCancel, Theme.GlyphAdd, Theme.GlyphDelete, Theme.GlyphOpen, Theme.GlyphFolder, Theme.GlyphMore,
                Theme.GlyphDown, Theme.GlyphRight, Theme.GlyphPower, Theme.GlyphRepair, Theme.GlyphSwitch, Theme.GlyphWarning,
                Theme.GlyphInfo, Theme.GlyphPackage, Theme.GlyphTasks, Theme.GlyphHome, Theme.GlyphUndo, Theme.GlyphSave,
                Theme.GlyphRocket, Theme.GlyphLink, Theme.GlyphLog, Theme.GlyphPlay, Theme.GlyphHistory, Theme.GlyphPin,
                Theme.GlyphGlobe, Theme.GlyphServer, Theme.GlyphSpeed,
            };
            int cell = 64;
            using (var bmp = new Bitmap(cell * 8, cell * ((glyphs.Length + 7) / 8)))
            using (Graphics g = Graphics.FromImage(bmp))
            using (Font f = Theme.IconFont(18f))
            using (var small = new Font("Consolas", 8f))
            {
                g.Clear(Color.White);
                for (int i = 0; i < glyphs.Length; i++)
                {
                    var r = new Rectangle(i % 8 * cell, i / 8 * cell, cell, cell - 14);
                    Theme.DrawGlyph(g, glyphs[i], f, Color.Black, r);
                    TextRenderer.DrawText(g, ((int)glyphs[i]).ToString("X4"), small, new Rectangle(r.X, r.Bottom, cell, 14), Color.Gray,
                        TextFormatFlags.HorizontalCenter);
                }
                bmp.Save(png, ImageFormat.Png);
            }
            return 0;
        }
    }
}
