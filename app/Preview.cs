using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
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
            // CLASHGUARD_CLIPCHECK=1: also list what sticks out of its parent (the screen cuts it off), next to the picture.
            if (Environment.GetEnvironmentVariable("CLASHGUARD_CLIPCHECK") == "1")
            {
                var found = new List<string>();
                Clipped(f, found);
                File.WriteAllLines(png + ".clip.txt", found);
            }
            // The window's content only (the title bar renders in an old style off screen), framed.
            Point origin = f.PointToScreen(Point.Empty);
            var client = new Rectangle(origin.X - f.Left, origin.Y - f.Top, f.ClientSize.Width, f.ClientSize.Height);
            using (var whole = new Bitmap(f.Width, f.Height))
            using (var bmp = new Bitmap(client.Width, client.Height))
            {
                // CLASHGUARD_SHOT=print: as the screen shows it. DrawToBitmap does not clip a control to its parent,
                // so something cut off at a card's edge looks whole in the default capture.
                if (Environment.GetEnvironmentVariable("CLASHGUARD_SHOT") == "print")
                    using (Graphics g = Graphics.FromImage(whole))
                    {
                        IntPtr hdc = g.GetHdc();
                        PrintWindow(f.Handle, hdc, 2); // PW_RENDERFULLCONTENT
                        g.ReleaseHdc(hdc);
                    }
                else f.DrawToBitmap(whole, new Rectangle(0, 0, f.Width, f.Height));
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

        /// <summary>Visible controls that reach outside their parent's client area (scrolling panels aside).</summary>
        static void Clipped(Control parent, List<string> found)
        {
            var sp = parent as ScrollableControl;
            bool scrolls = sp != null && sp.AutoScroll;
            foreach (Control c in parent.Controls)
            {
                if (!c.Visible) continue;
                Rectangle b = c.Bounds, room = parent.ClientRectangle;
                if (!scrolls && !(parent is Form) && c.Width > 0 && c.Height > 0 && !room.Contains(b))
                {
                    var over = new List<string>();
                    if (b.Left < 0) over.Add("left " + (-b.Left));
                    if (b.Top < 0) over.Add("top " + (-b.Top));
                    if (b.Right > room.Width) over.Add("right " + (b.Right - room.Width));
                    if (b.Bottom > room.Height) over.Add("bottom " + (b.Bottom - room.Height));
                    found.Add(Name(c) + " in " + Name(parent) + " < " + Name(parent.Parent) + ": " + string.Join(", ", over) + " px");
                }
                Clipped(c, found);
            }
        }

        static string Name(Control c)
        {
            if (c == null) return "-";
            string t = (c.Text ?? "").Replace("\n", " ");
            if (t.Length > 24) t = t.Substring(0, 24) + "…";
            return c.GetType().Name + (t.Length > 0 ? " \"" + t + "\"" : "");
        }

        [DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        /// <summary>
        /// Like <see cref="Shot"/> for a window showing a web page: it stays open for
        /// <paramref name="waitMs"/> so the page can load, and is captured as the screen shows it
        /// (a web page draws outside what DrawToBitmap sees).
        /// </summary>
        public static int ShotLive(Form f, string png, int waitMs, Action afterShow = null)
        {
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-20000, -20000);
            f.ShowInTaskbar = false;
            f.Show();
            Application.DoEvents();
            if (afterShow != null) afterShow();
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < waitMs)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(30);
            }
            Point origin = f.PointToScreen(Point.Empty);
            var client = new Rectangle(origin.X - f.Left, origin.Y - f.Top, f.ClientSize.Width, f.ClientSize.Height);
            using (var whole = new Bitmap(f.Width, f.Height))
            using (var live = new Bitmap(f.Width, f.Height))
            using (var bmp = new Bitmap(client.Width, client.Height))
            {
                // The window's own controls as DrawToBitmap paints them, the browser as the compositor shows it.
                f.DrawToBitmap(whole, new Rectangle(0, 0, f.Width, f.Height));
                using (Graphics g = Graphics.FromImage(live))
                {
                    IntPtr hdc = g.GetHdc();
                    PrintWindow(f.Handle, hdc, 2); // PW_RENDERFULLCONTENT
                    g.ReleaseHdc(hdc);
                }
                using (Graphics g = Graphics.FromImage(whole))
                    foreach (Control web in Browsers(f))
                    {
                        Point p = web.PointToScreen(Point.Empty);
                        var r = new Rectangle(p.X - f.Left, p.Y - f.Top, web.Width, web.Height);
                        g.DrawImage(live, r, r, GraphicsUnit.Pixel);
                    }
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

        static System.Collections.Generic.IEnumerable<Control> Browsers(Control c)
        {
            foreach (Control child in c.Controls)
            {
                if (child is Microsoft.Web.WebView2.WinForms.WebView2 && child.Visible) yield return child;
                foreach (Control b in Browsers(child)) yield return b;
            }
        }

        /// <summary>
        /// ClashGuard.exe --preview-status &lt;png&gt; [good|off|bad|new|leak|udpleak|claudeleak|hosting|mixed|checking|failrun|norun|hideip|restricted|ipchange|risky|dnsleak|nopolicy|folder|folderok|directgone|others|othersdown]
        /// [WxH] [page] [arg]: the window at that client size in 96-DPI pixels (default 1140x800; narrower than 940
        /// shrinks the side bar to icons, and a narrow overview stacks in one column), showing page:
        /// overview (default), ipsuper|ippure|netcoffee (loads the real site; arg = milliseconds to wait,
        /// default 20000; what the IPSuper page showed goes to &lt;png&gt;.probe.txt), nodes (arg = a profile.yaml),
        /// run, wizard, accept (验收), help (遇到问题), diag (遇到问题 scrolled to 导出诊断包) or settings.
        /// </summary>
        public static int Status(string png, string state, string size = null, string page = null, string arg = null)
        {
            var l = new LocalState
            {
                Time = DateTime.Now, Deployed = true, RestoreAvailable = true, FirewallBlock = false, GuardRules = 0,
                FirewallDetail = "域放行，专用放行，公用放行", TunUp = true,
                Wfp = new ClashGuardWfp.State { Known = true, SubLayer = true, Filters = 22, BootFilters = 22, Slots = 22, BlockAll = true, DirectFilters = 4, DirectBootFilters = 4 },
                ServiceInstalled = true, ServiceRunning = true, ClientRunning = true,
                WatchdogLast = DateTime.Now.AddSeconds(-40), OtherOutboundAllow = 0, ChromeWebRtc = "disable_non_proxied_udp",
                EdgeWebRtc = "disable_non_proxied_udp", ChromeInstalled = true, EdgeInstalled = true, FirefoxProfiles = 1, FirefoxRelayOnly = 1,
                DirectApps = new System.Collections.Generic.List<string> { @"C:\Program Files\ToDesk\ToDesk.exe", @"D:\Steam\steam.exe" },
            };
            DirectApps.PreviewNames = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { @"C:\Program Files\ToDesk\ToDesk.exe", "ToDesk" }, { @"D:\Steam\steam.exe", "Steam" },
            };
            var x = new ExitState
            {
                Time = DateTime.Now,
                Domestic = new ExitInfo { Ok = true, Ip = "198.51.100.23", Where = "中国 上海 电信", Country = "CN" },
                Overseas = new ExitInfo { Ok = true, Ip = "203.0.113.45", Where = "US", Country = "US" },
                Claude = new ExitInfo { Ok = true, Ip = "203.0.113.45", Where = "US", Country = "US" },
                Type = new IpType { Time = DateTime.Now, Ok = true, Ip = "203.0.113.45", Country = "US", Isp = "Example Cable", As = "AS64500 Example Cable Communications" },
                Pure = new IpPure
                {
                    Time = DateTime.Now, Ok = true, ForIp = "203.0.113.45", Ip = "203.0.113.45", CountryCode = "US", Country = "United States",
                    Region = "New Jersey", City = "Newark", Asn = 64500, AsOrg = "Example Cable", Score = 3, Residential = true,
                },
                Trust = new IpTrust
                {
                    Time = DateTime.Now, Ok = true, ForIp = "203.0.113.45", CountryCode = "US", Country = "United States", Region = "New Jersey", City = "Newark",
                    Asn = 64500, AsOrg = "Example Cable", Score = 92, Residential = true,
                },
                Udp = new UdpState
                {
                    Time = DateTime.Now,
                    Domestic = new[] { new StunReply { Server = "stun.miwifi.com:3478", Mapped = "198.51.100.23" } },
                    Overseas = new[] { new StunReply { Server = "stun.l.google.com:19302", Error = "无响应" }, new StunReply { Server = "stun.cloudflare.com:3478", Error = "无响应" } },
                },
                Dns = new DnsState
                {
                    Time = DateTime.Now.AddMinutes(-8), ForIp = "203.0.113.45", FakeIp = true, FakeIpAnswer = "198.18.0.77", Ok = true, SeenIp = "203.0.113.45",
                    Servers = new System.Collections.Generic.List<DnsServer> { new DnsServer { Ip = "203.0.113.45", Country = "US", CountryName = "USA", Org = "Example Cable Communications" } },
                },
            };
            x.Route = state == "jumponly" ? new RouteInfo { Jump = "HY2-Tokyo", JumpType = "hysteria2" }
                                          : new RouteInfo { Jump = "HY2-Tokyo", JumpType = "hysteria2", Residential = "US-Residential-NJ" };
            History.PreviewEvents = SampleHistory(state);
            Records.PreviewExtra = SampleRecords();
            int streak = 0;
            switch (state)
            {
                case "off": l.OffFlag = true; l.Wfp = new ClashGuardWfp.State { Known = true, Slots = 22 }; break;
                // 暂停保护: the filters are off until 23 minutes from now.
                case "paused": l.PauseUntil = DateTime.Now.AddMinutes(23); l.Wfp = new ClashGuardWfp.State { Known = true, Slots = 22 }; break;
                case "new":
                    l.Deployed = false; l.RestoreAvailable = false; l.Wfp = new ClashGuardWfp.State { Known = true, Slots = 22 }; l.WatchdogLast = null;
                    l.DirectApps.Clear(); l.ChromeWebRtc = l.EdgeWebRtc = null; l.FirefoxRelayOnly = 0;
                    break;
                case "bad": x.Overseas = new ExitInfo { Ok = false, Error = "超时" }; streak = 2; l.TunUp = false; break;
                case "leak": x.Overseas = new ExitInfo { Ok = true, Ip = "198.51.100.23", Where = "中国 上海 电信", Country = "CN" }; break;
                case "udpleak": x.Udp.Overseas[0] = new StunReply { Server = "stun.l.google.com:19302", Mapped = "198.51.100.23" }; break;
                case "claudeleak": x.Claude = new ExitInfo { Ok = true, Ip = "198.51.100.23", Where = "CN", Country = "CN" }; break;
                case "hosting":
                    x.Type.Hosting = true; x.Type.Isp = "Example Hosting"; x.Type.As = "AS64501 Example Hosting LLC";
                    x.Pure.Residential = false; x.Pure.Score = 78; x.Pure.Asn = 64501; x.Pure.AsOrg = "Example Hosting LLC"; x.Pure.Region = "Virginia"; x.Pure.City = "Ashburn";
                    break;
                case "mixed": x.Pure.Score = 41; x.Pure.Broadcast = true; x.Type.Hosting = true; x.Trust.Score = 58; break;
                case "risky": x.Trust.Score = 18; x.Trust.Vpn = true; x.Trust.Abuser = true; x.Trust.Residential = false; x.Trust.Datacenter = true; break;
                case "checking": x.Udp = null; x.Claude = null; x.Pure = null; x.Type = null; x.Trust = null; x.Dns = null; break;
                case "dnsleak": x.Dns.Servers.Add(new DnsServer { Ip = "198.51.100.53", Country = "CN", CountryName = "China", Org = "Example Telecom" }); break;
                case "nopolicy": l.ChromeWebRtc = null; l.EdgeWebRtc = null; l.FirefoxRelayOnly = 0; x.Dns.FakeIp = false; x.Dns.FakeIpAnswer = "93.184.215.14"; break;
                // Other accounts can change the program folder (设置 → 程序文件夹权限, and the overview's advice).
                case "folder": l.Folder = new FolderAcl.Result { Dir = @"D:\ClashGuard", Writers = { @"NT AUTHORITY\Authenticated Users" } }; break;
                case "folderok": l.Folder = new FolderAcl.Result { Dir = @"D:\ClashGuard" }; break;
                // A direct program an update moved (its old path is gone): 重新选择.
                case "directgone": l.DirectApps[1] = @"D:\Steam-old\steam.exe"; break;
                // v2rayN and its core still run after setup (it starts at login): the network comes and goes.
                case "others": l.OtherClients = new System.Collections.Generic.List<string> { "v2rayN", "xray" }; break;
                case "othersdown": l.OtherClients = new System.Collections.Generic.List<string> { "v2rayN", "xray" }; x.Overseas = new ExitInfo { Ok = false, Error = "超时" }; streak = 2; break;
            }
            Verdict v = Probe.Evaluate(l, x, streak);
            var run = new LastRun { LogPath = "run-acceptance.log", Time = DateTime.Now.AddMinutes(-42), Finished = true, Tests = new System.Collections.Generic.List<TestResult>() };
            foreach (int n in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 12 })
                run.Tests.Add(new TestResult { Number = n, State = state == "failrun" && n == 4 ? "FAIL" : "PASS", Detail = state == "failrun" && n == 4 ? "ipify=timeout ipinfo=203.0.113.45 httpbin=203.0.113.45" : "" });
            foreach (int n in new[] { 9, 10, 11 }) run.Tests.Add(new TestResult { Number = n, State = "SKIP", Detail = "not run" });
            var hard = new LastRun { LogPath = "run-disruptive.log", Time = DateTime.Now.AddDays(-1).AddMinutes(-20), Finished = true, Tests = new System.Collections.Generic.List<TestResult>() };
            foreach (int n in new[] { 11, 9, 10 })
                hard.Tests.Add(new TestResult { Number = n, State = state == "failrun" && n == 9 ? "FAIL" : "PASS", Detail = state == "failrun" && n == 9 ? "claude=000/28 ipify=000/28 baidu=000/28 baiduTries=3" : "" });
            LastRun.Preview = true;
            LastRun.OverrideDisruptive = state == "norun" ? null : hard;
            RouteMap.Still = true; // one still frame of the moving dots
            LastRun.Override = state == "norun" ? null : run;
            IpSuperResult.PreviewOut = png + ".probe.txt";
            WebPage.DataFolder = Path.Combine(Path.GetTempPath(), "ClashGuard-preview-webview2");
            bool web = page == "ipsuper" || page == "ippure" || page == "netcoffee";
            if (!web && state != "new" && state != "checking")
                IpSuperResult.Last = new IpSuperResult { Time = DateTime.Now.AddMinutes(-12), Ip = "203.0.113.45", Score = "96", Badge = "安全", Threats = "0" };
            var f = new StatusForm(null);
            int w = 1140, h = 800;
            if (!string.IsNullOrEmpty(size))
            {
                string[] p = size.Split('x');
                if (p.Length == 2) { int.TryParse(p[0], out w); int.TryParse(p[1], out h); }
            }
            f.ClientSize = Ui.Size(w, h);
            f.PreviewHideIps(state == "hideip");
            if (state == "update") f.PreviewUpdate(new Release { Tag = "v0.4.2", Version = new Version(0, 4, 2) });
            string notice = state == "ipchange"
                ? "14:05 海外出口 IP 变了：203.0.113.12（US）→ 203.0.113.45（US）\n不是你切换的话，先别登录重要账号：可能是住宅服务商换了 IP，或者在 Clash Verge 里选了别的节点。"
                : null;
            f.Render(l, x, v, false, state == "restricted", notice);
            Action open = () => { };
            switch (page ?? "")
            {
                case "ipsuper": case "ippure": case "netcoffee": open = () => f.OpenSite(page); break;
                case "nodes": open = () => f.OpenNodes(NodesForm.Preview(arg)); break;
                case "run": open = () => f.OpenRunner(RunnerForm.Preview("pass")); break;
                case "wizard": open = () => f.OpenWizard(WizardForm.Preview(0)); break;
                case "diag": open = () => f.OpenDiagnostics(false); break;
                case "help": open = () => f.OpenHelp(); break;
                case "settings": open = () => f.OpenSettings(); break;
                case "accept": open = () => f.OpenAcceptancePage(); break;
                case "records": open = () => f.OpenRecords(arg == "yesterday" ? DateTime.Today.AddDays(-1) : (DateTime?)null); break;
                case "end": open = f.PreviewScrollToEnd; break;
            }
            if (web)
            {
                int wait;
                if (!int.TryParse(arg, out wait)) wait = 20000;
                return ShotLive(f, png, wait, open);
            }
            return Shot(f, png, open);
        }

        /// <summary>
        /// A month of sample history: most days from morning to late at night, a few days off, short
        /// cuts now and then, an exit change and a switch; today up to now.
        /// </summary>
        /// <summary>记录: today's script runs and watchdog lines, as SampleHistory's day goes.</summary>
        static System.Collections.Generic.List<RecordEvent> SampleRecords()
        {
            DateTime n = DateTime.Now;
            return new System.Collections.Generic.List<RecordEvent>
            {
                new RecordEvent { Time = n.AddHours(-6.35), Mark = Mark.Ok, Text = L.T("普通验收", "Acceptance"), Detail = L.T("通过 9 项", "9 passed"), LogPath = "run-acceptance.log", Kind = "run:acceptance" },
                new RecordEvent { Time = n.AddHours(-4.2), Mark = Mark.Ok, Text = L.T("暂停断网保护 15 分钟，" + n.AddHours(-3.95).ToString("HH:mm") + " 自动恢复", "Paused protection for 15 min, back at " + n.AddHours(-3.95).ToString("HH:mm")), LogPath = "run-pause.log", Kind = "run:pause" },
                new RecordEvent { Time = n.AddHours(-3.95), Mark = Mark.Ok, Text = L.T("暂停结束，自愈任务恢复了断网保护", "The pause ended; the watchdog turned protection back on"), Kind = "wd:back" },
                new RecordEvent { Time = n.AddHours(-0.7), Mark = Mark.Warn, Text = L.T("自愈任务补回了断网保护的过滤规则", "The watchdog put the protection filters back"), Detail = L.T("发现过滤规则缺失或不完整", "It found them missing or incomplete"), Kind = "wd:repaired" },
            };
        }

        static System.Collections.Generic.List<HistoryEvent> SampleHistory(string state)
        {
            DateTime n = DateTime.Now, today = n.Date;
            var list = new System.Collections.Generic.List<HistoryEvent>();
            Action<DateTime, string, string> add = (t, k, a) => { if (t < n) list.Add(new HistoryEvent { Time = t, Kind = k, Arg = a ?? "" }); };
            for (int k = 30; k >= 1; k--)
            {
                if (k == 23 || k == 16 || k == 9) continue; // the PC stayed off
                DateTime d = today.AddDays(-k);
                add(d.AddHours(8 + (k % 3) * 0.5), "start", "0.7.0");
                add(d.AddHours(8.01 + (k % 3) * 0.5), "ok", null);
                if (k % 5 == 2) { add(d.AddHours(14.2), "cut", null); add(d.AddHours(14.25), "ok", null); }
                if (k == 12) { add(d.AddHours(20.1), "cut", null); add(d.AddHours(20.4), "ok", null); }
                if (k == 11) add(d.AddHours(10.5), "exit", "");
                if (k == 4) add(d.AddHours(16), "exit", "switched");
                add(d.AddHours(23.5 - (k % 4) * 0.25), "sleep", null);
            }
            add(today.AddHours(0.02), "start", App.Version);
            add(today.AddHours(0.03), "ok", null);
            add(n.AddHours(-6.4), "verge", "2.5.11");
            add(n.AddHours(-4.2), "off", "paused");
            add(n.AddHours(-3.95), "ok", null);
            add(n.AddHours(-2.05), "cut", null);
            add(n.AddHours(-1.98), "ok", null);
            if (state == "leak") add(n.AddHours(-0.3), "leak", null);
            if (state == "new") list.Clear();
            list.Sort((a, b) => a.Time.CompareTo(b.Time));
            return list;
        }

        /// <summary>ClashGuard.exe --preview-run &lt;png&gt; [running|pass|fail|off]</summary>
        public static int Runner(string png, string state)
        {
            return Shot(RunnerForm.Preview(state), png);
        }

        /// <summary>ClashGuard.exe --preview-dialog &lt;png&gt; [off|close|info|error]: the themed message box with sample text.</summary>
        public static int Dialog(string png, string kind)
        {
            DialogForm f;
            switch (kind)
            {
                case "close":
                    f = new DialogForm("这些改动还没生效：\n• 新增住宅「美国 住宅 2」\n• 出口方式改成链式代理", "ClashGuard · 不保存就关闭吗？",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2, "不保存，关闭", "返回");
                    break;
                case "update":
                    var r = new Release { Tag = "v0.4.2", Notes = "## 新功能\n- **一键更新**：有新版本时在左边和托盘菜单提示\n- 部署向导卡住时可以直接导出诊断包\n- 深色界面，概览改成线路图\n\n## 修复\n- 直连（只走跳板）部署时不再要求住宅" };
                    f = new DialogForm("当前版本为 0.4.1。本次更新内容：\n" + Updater.Summary(r) + "\n\n将从 GitHub 下载新版本，校验后替换程序文件夹中的文件，并自动重新启动 ClashGuard，约需半分钟。期间断网保护持续有效，节点和设置均会保留。",
                        "ClashGuard · 更新到 v0.4.2？", MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, "下载并更新", "稍后再说");
                    break;
                case "info":
                    f = new DialogForm("已在桌面创建「ClashGuard 恢复网络」。\n无法上网且托盘程序无法打开时，双击它并在管理员确认中选择「是」。", "ClashGuard",
                        MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, null, null);
                    break;
                case "error":
                    f = new DialogForm("ClashGuard 出错了：未将对象引用设置到对象的实例。\n\n详情记在 C:\\Users\\me\\AppData\\Roaming\\ClashGuard\\app.log\n断网保护本身不受影响（它由系统计划任务维持）。",
                        "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1, null, null);
                    break;
                default:
                    f = new DialogForm(
                        "关闭后，代理一旦断开，所有程序都会直接使用你的真实 IP 联网，不再自动断网。\n\n" +
                        "• 接下来会弹出管理员确认（UAC），选择「是」后立即执行，中途不能停止。\n" +
                        "• 如果是误操作，执行页面中有「重新开启保护」，约 1-2 分钟即可恢复。\n\n" +
                        "如果只是无法上网，请先打开 Clash Verge 并等待约 1 分钟。",
                        "ClashGuard · 确定要关闭断网保护吗？", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                        "关闭保护", "暂不关闭");
                    break;
            }
            return Shot(f, png);
        }

        /// <summary>ClashGuard.exe --preview-menu &lt;png&gt;: the tray menu items on a white strip.</summary>
        public static int Menu(string png)
        {
            var strip = new ContextMenuStrip();
            MenuRenderer.Apply(strip);
            foreach (string t in new[] { "保护中", "-", "打开主界面", "管理节点（换住宅 / 加跳板）…", "立即检查", "-", "关闭断网保护（临时）…", "运行普通验收", "-", "更多", "断网了怎么办？", "退出 ClashGuard" })
            {
                if (t == "-") { strip.Items.Add(new ToolStripSeparator()); continue; }
                var mi = new ToolStripMenuItem(t) { Image = Theme.GlyphBitmap(Theme.GlyphHome, Theme.Muted, Ui.Px(16)) };
                if (t == L.T("更多", "More")) mi.DropDownItems.Add("x");
                strip.Items.Add(mi);
                MenuRenderer.Item(mi);
            }
            strip.Items[2].Select();
            var host = new Form { FormBorderStyle = FormBorderStyle.None, BackColor = Theme.Bg };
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
