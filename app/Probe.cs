using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;

namespace ClashGuard
{
    /// <summary>Machine state that can be read quickly without admin rights.</summary>
    sealed class LocalState
    {
        public DateTime Time;
        public bool Deployed;          // off.ps1 installed in the guard dir
        public bool RestoreAvailable;  // restore.ps1 installed in the guard dir
        public bool OffFlag;
        public bool FirewallBlock;     // all three profiles Enabled + outbound Block
        public string FirewallDetail = "";
        public string FirewallError;   // set when the state could not be read at all
        public string FirewallSource = "防火墙接口"; // or 注册表 when the COM API was blocked
        public int GuardRules = -1;    // rules in group ClashGuard (persistent store)
        public int OtherOutboundAllow = -1; // enabled outbound Allow outside ClashGuard
        public bool TunUp;
        public bool ServiceInstalled;
        public bool ServiceRunning;
        public bool ClientRunning;
        public DateTime? WatchdogLast;
        public string WatchdogLastLine = "";
        public bool WatchdogFailed;
    }

    sealed class ExitInfo
    {
        public bool Ok;
        public string Ip = "";
        public string Where = "";   // human readable location
        public string Country = ""; // ISO code when known
        public string Error = "";
    }

    sealed class ExitState
    {
        public DateTime Time;
        public ExitInfo Domestic;
        public ExitInfo Overseas;
    }

    enum Overall
    {
        Checking,
        NotDeployed,
        Protected,
        Off,
        Leak,
        TunDown,
        OverseasDown,
        AllDown,
        Abnormal,
    }

    enum Severity { Good, Info, Warn, Bad, Neutral }

    sealed class Verdict
    {
        public Overall State;
        public Severity Severity;
        public string Headline = "";
        public string Advice = "";
    }

    static class Probe
    {
        public const int WatchdogStaleMinutes = 5;

        // ---------------------------------------------------------------- local

        public static LocalState Local()
        {
            var s = new LocalState { Time = DateTime.Now };
            s.Deployed = File.Exists(Paths.OffScript);
            s.RestoreAvailable = File.Exists(Paths.RestoreScript);
            s.OffFlag = File.Exists(Paths.OffFlag);
            try { ReadFirewall(s); }
            catch (Exception e)
            {
                // Some antivirus (seen with Kingsoft/金山毒霸) denies the firewall COM API to
                // unknown exes in user folders such as the Desktop. The local policy store in
                // the registry holds the same profile and rule settings and stays readable.
                Exception inner = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                App.Log("firewall COM read failed, using registry: " + inner.GetType().Name + " " + inner.Message);
                try
                {
                    FirewallRegistry.Read(s);
                    s.FirewallSource = "注册表";
                }
                catch (Exception e2)
                {
                    s.FirewallError = inner.GetType().Name + " " + inner.Message + " / 注册表: " + e2.Message;
                    s.FirewallDetail = "读取失败";
                }
            }

            try
            {
                NetworkInterface tun = NetworkInterface.GetAllNetworkInterfaces()
                    .FirstOrDefault(n => string.Equals(n.Name, "Meta", StringComparison.OrdinalIgnoreCase));
                s.TunUp = tun != null && tun.OperationalStatus == OperationalStatus.Up;
            }
            catch { s.TunUp = false; }

            try
            {
                using (var sc = new ServiceController("clash_verge_service"))
                {
                    ServiceControllerStatus st = sc.Status;
                    s.ServiceInstalled = true;
                    s.ServiceRunning = st == ServiceControllerStatus.Running;
                }
            }
            catch (InvalidOperationException) { s.ServiceInstalled = false; }
            catch { }

            try
            {
                Process[] ps = Process.GetProcessesByName("clash-verge");
                s.ClientRunning = ps.Length > 0;
                foreach (Process p in ps) p.Dispose();
            }
            catch { }

            ReadWatchdog(s);
            return s;
        }

        static object GetProp(Type t, object o, string name, params object[] args)
        {
            return t.InvokeMember(name, BindingFlags.GetProperty, null, o, args);
        }

        /// <summary>
        /// Calls <paramref name="visit"/> for each rule of an INetFwRules collection,
        /// releasing every rule and the enumerator. Do not foreach over the collection:
        /// that never releases the enumerator, which holds a native copy of all rules
        /// (about 3.5 MB per call; gigabytes a day at the 10-second status refresh).
        /// Exceptions from <paramref name="visit"/> skip that rule.
        /// </summary>
        public static void EachRule(object rules, Action<object> visit)
        {
            object enumerator = null;
            try
            {
                enumerator = rules.GetType().InvokeMember("_NewEnum", BindingFlags.GetProperty, null, rules, null);
                var adapter = enumerator as ICustomAdapter;
                if (adapter != null) enumerator = adapter.GetUnderlyingObject();
                var ev = (System.Runtime.InteropServices.ComTypes.IEnumVARIANT)enumerator;
                var buf = new object[1];
                while (ev.Next(1, buf, IntPtr.Zero) == 0)
                {
                    object r = buf[0];
                    buf[0] = null;
                    if (r == null) continue;
                    try { visit(r); }
                    catch { }
                    finally { Marshal.ReleaseComObject(r); }
                }
            }
            finally
            {
                if (enumerator != null && Marshal.IsComObject(enumerator)) Marshal.ReleaseComObject(enumerator);
            }
        }

        static void ReadFirewall(LocalState s)
        {
            Type t = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            object pol = Activator.CreateInstance(t);
            try
            {
                bool allBlock = true;
                var sb = new StringBuilder();
                int[] ids = { 1, 2, 4 };
                string[] names = { "域", "专用", "公用" };
                for (int i = 0; i < ids.Length; i++)
                {
                    bool en = Convert.ToBoolean(GetProp(t, pol, "FirewallEnabled", ids[i]));
                    int outAct = Convert.ToInt32(GetProp(t, pol, "DefaultOutboundAction", ids[i]));
                    bool block = en && outAct == 0; // NET_FW_ACTION_BLOCK = 0
                    if (!block) allBlock = false;
                    if (sb.Length > 0) sb.Append("，");
                    sb.Append(names[i]).Append(en ? (outAct == 0 ? "阻断" : "放行") : "防火墙关");
                }
                s.FirewallBlock = allBlock;
                s.FirewallDetail = sb.ToString();

                int guard = 0, other = 0;
                object rules = GetProp(t, pol, "Rules");
                try
                {
                    EachRule(rules, r =>
                    {
                        Type rt = r.GetType();
                        string g = GetProp(rt, r, "Grouping") as string;
                        if (g == "ClashGuard") guard++;
                        else if (Convert.ToInt32(GetProp(rt, r, "Direction")) == 2 && Convert.ToInt32(GetProp(rt, r, "Action")) == 1 &&
                                 Convert.ToBoolean(GetProp(rt, r, "Enabled")) && g != "ClashGuardRepair") other++;
                    });
                }
                finally { Marshal.ReleaseComObject(rules); }
                s.GuardRules = guard;
                s.OtherOutboundAllow = other;
            }
            finally
            {
                Marshal.ReleaseComObject(pol);
            }
        }

        static void ReadWatchdog(LocalState s)
        {
            try
            {
                string tail = ReadTail(Paths.WatchdogLog, 4096);
                if (tail == null) return;
                string last = tail.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
                s.WatchdogLastLine = last;
                s.WatchdogFailed = last.Contains("FAIL:");
                Match m = Regex.Match(last, @"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}");
                DateTime dt;
                if (m.Success && DateTime.TryParseExact(m.Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    s.WatchdogLast = dt;
            }
            catch { }
        }

        /// <summary>Last <paramref name="bytes"/> of a file that another process may be writing.</summary>
        public static string ReadTail(string path, int bytes)
        {
            if (!File.Exists(path)) return null;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long start = Math.Max(0, fs.Length - bytes);
                fs.Seek(start, SeekOrigin.Begin);
                var buf = new byte[fs.Length - start];
                int read = 0;
                while (read < buf.Length)
                {
                    int n = fs.Read(buf, read, buf.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                string text = new UTF8Encoding(false).GetString(buf, 0, read);
                if (start > 0)
                {
                    int nl = text.IndexOf('\n');
                    if (nl >= 0) text = text.Substring(nl + 1); // drop the partial first line
                }
                return text.TrimStart('﻿');
            }
        }

        // ---------------------------------------------------------------- exits

        // Same sources as acceptance.ps1 (tests 3 and 6). 1.1.1.1 needs no DNS and
        // falls through to MATCH, so it shows the residential exit.
        const string DomesticUrl = "https://myip.ipip.net";
        const string OverseasUrl = "https://1.1.1.1/cdn-cgi/trace";
        const string OverseasFallbackUrl = "https://cf.ipsuper.com/cdn-cgi/trace";

        public static ExitState Exits()
        {
            var st = new ExitState { Time = DateTime.Now };
            st.Domestic = CheckDomestic();
            st.Overseas = CheckOverseas(OverseasUrl);
            if (!st.Overseas.Ok)
            {
                ExitInfo fb = CheckOverseas(OverseasFallbackUrl);
                if (fb.Ok) st.Overseas = fb;
            }
            return st;
        }

        static ExitInfo CheckDomestic()
        {
            var e = new ExitInfo();
            try
            {
                string body = HttpGet(DomesticUrl, 8000);
                Match ip = Regex.Match(body, @"\b\d{1,3}(?:\.\d{1,3}){3}\b");
                if (!ip.Success) { e.Error = "返回内容无法识别"; return e; }
                e.Ok = true;
                e.Ip = ip.Value;
                Match where = Regex.Match(body, "来自于[：:](.*)");
                if (where.Success) e.Where = Regex.Replace(where.Groups[1].Value, @"\s+", " ").Trim();
                if (e.Where.StartsWith("中国")) e.Country = "CN";
            }
            catch (Exception ex) { e.Error = Short(ex); }
            return e;
        }

        static ExitInfo CheckOverseas(string url)
        {
            var e = new ExitInfo();
            try
            {
                string body = HttpGet(url, 8000);
                Match ip = Regex.Match(body, @"(?m)^ip=(\S+)");
                Match loc = Regex.Match(body, @"(?m)^loc=([A-Z]{2})");
                if (!ip.Success) { e.Error = "返回内容无法识别"; return e; }
                e.Ok = true;
                e.Ip = ip.Groups[1].Value;
                e.Country = loc.Success ? loc.Groups[1].Value : "";
                e.Where = e.Country;
            }
            catch (Exception ex) { e.Error = Short(ex); }
            return e;
        }

        static string HttpGet(string url, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Proxy = null; // TUN carries everything; never use the system proxy
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.KeepAlive = false;
            req.UserAgent = "ClashGuard/" + App.Version;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (var rd = new StreamReader(s, Encoding.UTF8))
            {
                return rd.ReadToEnd();
            }
        }

        static string Short(Exception ex)
        {
            var we = ex as WebException;
            if (we != null)
            {
                switch (we.Status)
                {
                    case WebExceptionStatus.Timeout: return "超时";
                    case WebExceptionStatus.NameResolutionFailure: return "域名解析失败";
                    case WebExceptionStatus.ConnectFailure: return "连接失败";
                    case WebExceptionStatus.ConnectionClosed:
                    case WebExceptionStatus.ReceiveFailure:
                    case WebExceptionStatus.SendFailure: return "连接被断开";
                    case WebExceptionStatus.TrustFailure:
                    case WebExceptionStatus.SecureChannelFailure: return "TLS 失败";
                    case WebExceptionStatus.ProtocolError:
                        var r = we.Response as HttpWebResponse;
                        return r != null ? "HTTP " + (int)r.StatusCode : "HTTP 错误";
                }
            }
            return ex.GetType().Name;
        }

        // ---------------------------------------------------------------- verdict

        public static bool IsLeak(ExitState x)
        {
            if (x == null || x.Overseas == null || !x.Overseas.Ok) return false;
            if (x.Overseas.Country == "CN") return true;
            return x.Domestic != null && x.Domestic.Ok && x.Domestic.Ip == x.Overseas.Ip;
        }

        public static bool WatchdogStale(LocalState l)
        {
            return !l.WatchdogLast.HasValue ||
                   (DateTime.Now - l.WatchdogLast.Value).TotalMinutes > WatchdogStaleMinutes;
        }

        /// <param name="overseasFailStreak">consecutive overseas failures; one miss is not enough to alarm</param>
        public static Verdict Evaluate(LocalState l, ExitState x, int overseasFailStreak)
        {
            var v = new Verdict();
            if (l == null)
            {
                v.State = Overall.Checking; v.Severity = Severity.Neutral; v.Headline = "正在检查…";
                return v;
            }
            bool leak = IsLeak(x);

            if (!l.Deployed)
            {
                v.State = Overall.NotDeployed; v.Severity = Severity.Neutral;
                v.Headline = "没有开启断网保护";
                v.Advice = "点「开始部署」，跟着向导一步步做（也可以按 README 发给 AI 部署）。\n恢复到部署前之后想重新开启，也是点「开始部署」。";
                if (leak) v.Advice = "海外网站现在看到的是国内 IP。\n" + v.Advice;
                return v;
            }
            if (l.OffFlag)
            {
                v.State = Overall.Off; v.Severity = Severity.Warn;
                v.Headline = "断网保护已关闭";
                v.Advice = "现在代理一挂，程序会直接用真实 IP 上网。\n用完记得打开「断网保护」开关。";
                if (leak) v.Advice = "海外网站现在看到的是国内 IP（真实 IP）。\n" + v.Advice;
                return v;
            }
            // Unreadable is not the same as open: judge by the other signals instead of alarming.
            if (!l.FirewallBlock && l.FirewallError == null)
            {
                v.State = Overall.Abnormal; v.Severity = Severity.Bad;
                v.Headline = "保护异常：防火墙没有处于阻断状态";
                v.Advice = "自愈任务每分钟会修一次。超过 2 分钟还是这样，打开「断网保护」开关重新部署。";
                return v;
            }
            if (leak)
            {
                v.State = Overall.Leak; v.Severity = Severity.Bad;
                v.Headline = "检测到泄漏：海外网站看到的是国内 IP";
                v.Advice = "先别登录重要账号。点「导出诊断包」，把诊断包发到 GitHub Issues。";
                return v;
            }
            if (!l.ServiceRunning || !l.TunUp)
            {
                v.State = Overall.TunDown; v.Severity = Severity.Warn;
                v.Headline = l.ServiceRunning ? "虚拟网卡（TUN）没起来" : "Clash Verge 服务没在运行";
                v.Advice = "现在所有程序都上不了网，这是保护在起作用，不会漏 IP。\n" +
                           "打开 Clash Verge → 设置 → 虚拟网卡模式，确认已开启；提示装服务就点「安装服务」。";
                return v;
            }
            if (x != null && x.Domestic != null && x.Overseas != null && !x.Domestic.Ok && !x.Overseas.Ok && overseasFailStreak >= 2)
            {
                v.State = Overall.AllDown; v.Severity = Severity.Warn;
                v.Headline = "国内外网站都连不上";
                v.Advice = "Clash Verge 内核可能卡住了：在 Clash Verge 里重启内核，或退出后重新打开。\n保护仍然开着，不会漏 IP。";
                return v;
            }
            if (x != null && x.Overseas != null && !x.Overseas.Ok && overseasFailStreak >= 2)
            {
                v.State = Overall.OverseasDown; v.Severity = Severity.Warn;
                v.Headline = "海外网站连不上";
                v.Advice = "跳板节点或住宅代理可能挂了（或住宅已过期）。保护正常，不会漏出真实 IP。\n点「管理节点」换个跳板或住宅，或检查住宅代理。";
                return v;
            }

            v.State = Overall.Protected;
            v.Severity = Severity.Good;
            v.Headline = "保护中";
            if (x == null || x.Overseas == null) v.Advice = "正在检查出口 IP…";
            else if (!x.Overseas.Ok) v.Advice = "海外检测失败一次，正在复查…";
            else v.Advice = "海外出口 " + x.Overseas.Country + " " + x.Overseas.Ip;

            if (l.FirewallError != null)
            {
                v.Severity = Severity.Info;
                v.Advice += "\n读不到防火墙状态（" + l.FirewallError + "），只能按其他迹象判断。";
            }
            else if (l.WatchdogFailed)
            {
                v.Severity = Severity.Info;
                v.Advice += "\n自愈任务上次报错，详情见诊断包。";
            }
            else if (WatchdogStale(l))
            {
                v.Severity = Severity.Info;
                v.Advice += "\n自愈任务超过 " + WatchdogStaleMinutes + " 分钟没运行：先运行验收 1-8；要重新部署就把「断网保护」开关关掉再打开。";
            }
            return v;
        }
    }
}
