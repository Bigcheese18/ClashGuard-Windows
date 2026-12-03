using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace WfpProto
{
    sealed class Adapter
    {
        public string Name, Description, Id;
        public bool Up;
        public NetworkInterfaceType Type;
        public ulong Luid;
        public int IfIndex = -1;
        public IPAddress V4;
        public List<IPAddress> V4Gateways = new List<IPAddress>();
        public List<IPAddress> V4Dns = new List<IPAddress>();

        public string Identity
        {
            get { return "GUID " + Id + " · LUID " + Luid.ToString("X") + " · 序号 " + IfIndex + " · 地址 " + (V4 != null ? V4.ToString() : "无"); }
        }
    }

    enum Outcome { Ok, Blocked, Failed }

    sealed class Probe
    {
        public Outcome Outcome;
        public string Detail;  // why it failed, or what the site saw
        public long Ms;

        public string Text
        {
            get
            {
                if (Outcome == Outcome.Ok) return "通" + (string.IsNullOrEmpty(Detail) ? "" : "，" + Detail);
                if (Outcome == Outcome.Blocked) return "被拦（连接被拒绝访问，是过滤规则拦的）";
                return "不通（" + Detail + "）";
            }
        }
    }

    static class Net
    {
        public static List<Adapter> All()
        {
            var list = new List<Adapter>();
            foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
            {
                var a = new Adapter
                {
                    Name = n.Name,
                    Description = n.Description,
                    Id = n.Id,
                    Up = n.OperationalStatus == OperationalStatus.Up,
                    Type = n.NetworkInterfaceType,
                };
                try
                {
                    Guid g = new Guid(n.Id);
                    ulong luid;
                    if (Native.ConvertInterfaceGuidToLuid(ref g, out luid) == 0) a.Luid = luid;
                }
                catch (FormatException) { }
                try
                {
                    IPInterfaceProperties ip = n.GetIPProperties();
                    try
                    {
                        IPv4InterfaceProperties v4 = ip.GetIPv4Properties();
                        if (v4 != null) a.IfIndex = v4.Index;
                    }
                    catch (NetworkInformationException) { }
                    a.V4 = ip.UnicastAddresses.Select(u => u.Address).FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork);
                    a.V4Gateways = ip.GatewayAddresses.Select(g => g.Address)
                        .Where(x => x.AddressFamily == AddressFamily.InterNetwork && !x.Equals(IPAddress.Any)).ToList();
                    a.V4Dns = ip.DnsAddresses.Where(x => x.AddressFamily == AddressFamily.InterNetwork).ToList();
                }
                catch (NetworkInformationException) { }
                list.Add(a);
            }
            return list;
        }

        /// <summary>
        /// The Clash TUN adapter: the given name, else "Meta" (mihomo's default) or "Mihomo", else an
        /// adapter whose description says so, else one with an address in 198.18.0.0/15 (mihomo's TUN range).
        /// </summary>
        public static Adapter FindTun(string name)
        {
            List<Adapter> all = All();
            if (!string.IsNullOrEmpty(name))
                return all.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
            Func<Adapter, bool>[] tests =
            {
                a => string.Equals(a.Name, "Meta", StringComparison.OrdinalIgnoreCase) || string.Equals(a.Name, "Mihomo", StringComparison.OrdinalIgnoreCase),
                a => a.Description.IndexOf("Meta Tunnel", StringComparison.OrdinalIgnoreCase) >= 0 || a.Description.IndexOf("Mihomo", StringComparison.OrdinalIgnoreCase) >= 0,
                a => a.V4 != null && (HostOrder(a.V4) & 0xFFFE0000) == 0xC6120000,
            };
            foreach (var t in tests)
            {
                Adapter hit = all.Where(t).OrderByDescending(a => a.Up).FirstOrDefault();
                if (hit != null) return hit;
            }
            return null;
        }

        /// <summary>The real network adapter: up, has an IPv4 address and gateway, and is not the TUN.</summary>
        public static Adapter FindPhysical(Adapter tun)
        {
            return All().FirstOrDefault(a => a.Up && a.V4 != null && a.V4Gateways.Count > 0 &&
                a.Type != NetworkInterfaceType.Loopback && a.Type != NetworkInterfaceType.Tunnel &&
                (tun == null || a.Id != tun.Id) && (HostOrder(a.V4) & 0xFFFF0000) != 0xA9FE0000 &&
                (HostOrder(a.V4) & 0xFFFE0000) != 0xC6120000);
        }

        public static uint HostOrder(IPAddress a)
        {
            byte[] b = a.GetAddressBytes();
            return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
        }

        public static bool IsLan(IPAddress a)
        {
            if (a == null || a.AddressFamily != AddressFamily.InterNetwork) return false;
            uint h = HostOrder(a);
            return (h & 0xFF000000) == 0x0A000000 || (h & 0xFFF00000) == 0xAC100000 || (h & 0xFFFF0000) == 0xC0A80000 ||
                   (h & 0xFFFF0000) == 0xA9FE0000 || (h & 0xFFC00000) == 0x64400000;
        }

        /// <summary>Public IPs are shown with only the first two parts, like ClashGuard's 「隐藏 IP」.</summary>
        public static string Mask(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return "?";
            IPAddress a;
            if (!IPAddress.TryParse(ip, out a)) return "?";
            if (a.AddressFamily == AddressFamily.InterNetwork)
            {
                string[] p = ip.Split('.');
                return p[0] + "." + p[1] + ".*.*";
            }
            string[] q = ip.Split(':');
            return q[0] + ":" + (q.Length > 1 ? q[1] : "") + ":*";
        }

        // ---- probes ----

        /// <summary>A TCP connect, optionally from a given local address (to go around the TUN the way WebRTC can).</summary>
        public static Probe Tcp(IPAddress remote, int port, IPAddress bind, int timeoutMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var p = new Probe();
            using (var s = new Socket(remote.AddressFamily, SocketType.Stream, ProtocolType.Tcp))
            {
                try
                {
                    if (bind != null) s.Bind(new IPEndPoint(bind, 0));
                    IAsyncResult ar = s.BeginConnect(new IPEndPoint(remote, port), null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs))
                    {
                        p.Outcome = Outcome.Failed;
                        p.Detail = "超时";
                    }
                    else
                    {
                        s.EndConnect(ar);
                        p.Outcome = Outcome.Ok;
                    }
                }
                catch (SocketException e)
                {
                    Classify(p, e);
                }
            }
            p.Ms = sw.ElapsedMilliseconds;
            return p;
        }

        /// <summary>An HTTPS GET with no proxy; the body comes back in Detail's place through <paramref name="body"/>.</summary>
        public static Probe Http(string url, int timeoutMs, out string body)
        {
            body = null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var p = new Probe();
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Proxy = null;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.KeepAlive = false;
                req.ConnectionGroupName = Guid.NewGuid().ToString("N");
                req.UserAgent = "curl/8.9.1";
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    body = r.ReadToEnd();
                    p.Outcome = Outcome.Ok;
                }
            }
            catch (WebException e)
            {
                SocketException se = FindSocketError(e);
                if (se != null) Classify(p, se);
                else
                {
                    p.Outcome = Outcome.Failed;
                    p.Detail = WebStatus(e.Status);
                }
            }
            catch (Exception e)
            {
                p.Outcome = Outcome.Failed;
                p.Detail = e.GetType().Name + "：" + e.Message;
            }
            p.Ms = sw.ElapsedMilliseconds;
            return p;
        }

        /// <summary>Cloudflare's trace over 1.1.1.1 (no DNS needed): what an overseas site sees.</summary>
        public static Probe Overseas()
        {
            string body;
            Probe p = Http("https://1.1.1.1/cdn-cgi/trace", 10000, out body);
            if (p.Outcome == Outcome.Ok)
            {
                string ip = Field(body, "ip"), loc = Field(body, "loc");
                p.Detail = "网站看到 " + Mask(ip) + (loc != null ? "（" + loc + "）" : "");
            }
            return p;
        }

        /// <summary>myip.ipip.net: what a domestic site sees.</summary>
        public static Probe Domestic()
        {
            string body;
            Probe p = Http("https://myip.ipip.net", 10000, out body);
            if (p.Outcome == Outcome.Ok)
            {
                Match m = Regex.Match(body ?? "", @"\d{1,3}(\.\d{1,3}){3}");
                p.Detail = "网站看到 " + (m.Success ? Mask(m.Value) : "?");
            }
            return p;
        }

        static string Field(string body, string key)
        {
            if (body == null) return null;
            foreach (string line in body.Split('\n'))
                if (line.StartsWith(key + "=")) return line.Substring(key.Length + 1).Trim();
            return null;
        }

        static SocketException FindSocketError(Exception e)
        {
            for (Exception x = e; x != null; x = x.InnerException)
            {
                var se = x as SocketException;
                if (se != null) return se;
            }
            return null;
        }

        static void Classify(Probe p, SocketException e)
        {
            if (e.SocketErrorCode == SocketError.AccessDenied)
            {
                p.Outcome = Outcome.Blocked;
                return;
            }
            p.Outcome = Outcome.Failed;
            switch (e.SocketErrorCode)
            {
                case SocketError.TimedOut: p.Detail = "超时"; break;
                case SocketError.ConnectionRefused: p.Detail = "对方拒绝连接，端口没开"; break;
                case SocketError.HostNotFound:
                case SocketError.NoData:
                case SocketError.TryAgain: p.Detail = "域名解析失败"; break;
                case SocketError.NetworkUnreachable:
                case SocketError.HostUnreachable: p.Detail = "网络不可达"; break;
                case SocketError.AddressNotAvailable: p.Detail = "本机没有这个地址"; break;
                case SocketError.ConnectionReset: p.Detail = "连接被重置"; break;
                default: p.Detail = e.SocketErrorCode + "（" + e.ErrorCode + "）"; break;
            }
        }

        static string WebStatus(WebExceptionStatus s)
        {
            switch (s)
            {
                case WebExceptionStatus.NameResolutionFailure: return "域名解析失败";
                case WebExceptionStatus.Timeout: return "超时";
                case WebExceptionStatus.ConnectFailure: return "连接失败";
                case WebExceptionStatus.TrustFailure:
                case WebExceptionStatus.SecureChannelFailure: return "TLS 握手失败";
                case WebExceptionStatus.ProtocolError: return "网站返回错误";
                default: return s.ToString();
            }
        }
    }

    /// <summary>Windows Firewall through its COM API (HNetCfg.FwPolicy2), for the test in question 4.</summary>
    static class WinFirewall
    {
        public const string TestRuleName = "ClashGuard WFP 原型测试（放行本程序）";
        public static readonly int[] Profiles = { 1, 2, 4 }; // domain, private, public

        static object Policy() { return Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")); }
        static object Get(object o, string name, params object[] args) { return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, args); }
        static void Set(object o, string name, params object[] args) { o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, args); }
        static object Call(object o, string name, params object[] args) { return o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args); }

        public static string ProfileName(int p) { return p == 1 ? "域" : p == 2 ? "专用" : "公用"; }
        public static int CurrentProfiles() { return Convert.ToInt32(Get(Policy(), "CurrentProfileTypes")); }
        public static bool Enabled(int p) { return Convert.ToBoolean(Get(Policy(), "FirewallEnabled", p)); }
        public static bool OutboundBlocked(int p) { return Convert.ToInt32(Get(Policy(), "DefaultOutboundAction", p)) == 0; }

        public static Dictionary<int, bool> Snapshot()
        {
            return Profiles.ToDictionary(p => p, Enabled);
        }

        public static void SetAll(bool on)
        {
            object policy = Policy();
            foreach (int p in Profiles) Set(policy, "FirewallEnabled", p, on);
        }

        public static void Restore(Dictionary<int, bool> saved)
        {
            object policy = Policy();
            foreach (var kv in saved) Set(policy, "FirewallEnabled", kv.Key, kv.Value);
        }

        public static void AddAllowRule(string program)
        {
            RemoveRule();
            object rule = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule"));
            Set(rule, "Name", TestRuleName);
            Set(rule, "ApplicationName", program);
            Set(rule, "Direction", 2);          // outbound
            Set(rule, "Action", 1);             // allow
            Set(rule, "Profiles", 0x7FFFFFFF);  // all
            Set(rule, "Enabled", true);
            Call(Get(Policy(), "Rules"), "Add", rule);
        }

        public static void RemoveRule()
        {
            try { Call(Get(Policy(), "Rules"), "Remove", TestRuleName); }
            catch (Exception) { }
        }

        public static string Describe()
        {
            try
            {
                int cur = CurrentProfiles();
                return string.Join("；", Profiles.Select(p =>
                    ProfileName(p) + ((cur & p) != 0 ? "（当前）" : "") + "：" + (Enabled(p) ? "开" : "关") +
                    "，出站默认" + (OutboundBlocked(p) ? "阻止" : "允许")));
            }
            catch (Exception e) { return "读不到（" + e.Message + "）"; }
        }

        /// <summary>True when a current profile is on with outbound blocked by default (ClashGuard's kill switch is deployed).</summary>
        public static bool CurrentBlocksOutbound()
        {
            try
            {
                int cur = CurrentProfiles();
                return Profiles.Any(p => (cur & p) != 0 && Enabled(p) && OutboundBlocked(p));
            }
            catch (Exception) { return false; }
        }
    }
}
