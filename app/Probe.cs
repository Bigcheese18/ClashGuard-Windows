using System;
using System.Collections.Generic;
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
using System.Threading.Tasks;
using Microsoft.Win32;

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
        public ClashGuardWfp.State Wfp;    // the WFP kill switch (scripts\wfp.cs), read without admin
        public bool TunUp;
        public bool ServiceInstalled;
        public bool ServiceRunning;
        public bool ClientRunning;
        public DateTime? WatchdogLast;
        public string WatchdogLastLine = "";
        public bool WatchdogFailed;
        public string ChromeWebRtc;    // Chrome's WebRtcIPHandling policy; null when not set
        public string EdgeWebRtc;      // Edge's WebRtcLocalhostIpHandling policy; null when not set
        public bool ChromeInstalled, EdgeInstalled;
        public int FirefoxProfiles;    // this user's Firefox profiles
        public int FirefoxRelayOnly;   // of them, with relay_only in user.js
        public List<string> DirectApps = new List<string>(); // programs set to go direct (direct-apps.txt)
        public FolderAcl.Result Folder;   // who else can change the program folder; null for a dev build
        public DateTime? PauseUntil;      // local time a pause (暂停保护) ends; null when there is none
        public string VergeVersion = "";  // clash-verge.exe's file version; "" when not found
        public List<string> OtherClients = new List<string>(); // other proxy clients running (v2rayN, sing-box, xray...)
        public string ForeignProxy;       // the system proxy when it points somewhere other than Clash Verge; else null

        /// <summary>
        /// Paused (暂停保护): a pause is set and the filters are off. Once the time has come the
        /// watchdog puts them back within a minute; until then this still reads true.
        /// </summary>
        public bool Paused { get { return PauseUntil.HasValue && !OffFlag && !KillSwitchOn; } }

        /// <summary>Direct programs whose file is gone (an update moved them): they cannot go direct now.</summary>
        public List<string> MissingDirectApps { get { return DirectApps.Where(p => !ClashGuard.DirectApps.Exists(p)).ToList(); } }

        /// <summary>The Windows Firewall kill switch of ClashGuard 0.4 and earlier (outbound Block plus its rule group).</summary>
        public bool LegacyFirewall { get { return FirewallBlock && GuardRules > 0; } }

        /// <summary>The kill switch is in place: the WFP filters, or the old Windows Firewall kill switch.</summary>
        public bool KillSwitchOn { get { return (Wfp != null && Wfp.On) || LegacyFirewall; } }

        /// <summary>Known to be missing: both the WFP filters and the firewall were read, and neither blocks.</summary>
        public bool KillSwitchMissing { get { return !KillSwitchOn && Wfp != null && Wfp.Known && FirewallError == null; } }

        /// <summary>Why it is not known whether the kill switch is in place; null when it is known.</summary>
        public string KillSwitchReadError
        {
            get
            {
                if (KillSwitchOn) return null;
                if (Wfp == null || !Wfp.Known) return L.T("WFP：", "WFP: ") + (Wfp == null ? L.T("没有读", "not read") : Wfp.Error);
                if (FirewallError != null) return L.T("防火墙：", "Firewall: ") + FirewallError;
                return null;
            }
        }

        /// <summary>One line for the UI: what blocks the traffic that gets around the proxy.</summary>
        public string KillSwitchDetail
        {
            get
            {
                if (Wfp != null && Wfp.On)
                    return L.T("WFP 过滤规则 ", "WFP filters ") + Wfp.Filters + "/" + Wfp.Slots + L.T(" 条，开机副本 ", ", boot copies ") + Wfp.BootFilters + L.T(" 条", "");
                if (LegacyFirewall) return L.T("旧版防火墙方案：出站默认阻断 · 放行规则 ", "Old firewall scheme: outbound blocked by default · allow rules ") + GuardRules + L.T(" 条", "");
                if (Wfp != null && Wfp.Known && (Wfp.SubLayer || Wfp.Filters > 0)) return L.T("WFP 过滤规则不全（", "WFP filters incomplete (") + Wfp.Filters + "/" + Wfp.Slots + L.T(" 条）", ")");
                return L.T("未找到断网保护的过滤规则", "No protection filters found");
            }
        }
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
        public UdpState Udp;    // null until the first slow check (STUN and Claude run less often than the exits)
        public ExitInfo Claude; // what claude.ai's edge saw (its own rules, not MATCH); null like Udp
        public IpType Type;     // ip-api.com on the overseas exit; looked up again when that IP changes
        public IpPure Pure;     // IPPure on the overseas exit; same schedule as Type
        public IpTrust Trust;   // ip.net.coffee's Claude trust score for the overseas exit; same schedule
        public RouteInfo Route; // the nodes in use, read with the exits; null when unknown
        public DnsState Dns;    // the DNS leak test (DnsLeak); null until the first one, then every 30 minutes
        public bool Guarded;    // protection was on when these checks ran (a DNS test from the other state does not count)
    }

    /// <summary>The nodes overseas traffic goes through now, by name.</summary>
    sealed class RouteInfo
    {
        public string Jump;         // the jump node in use; null with 只用住宅
        public string JumpType;     // its protocol (hysteria2, vless, ...); null when unknown
        public string Residential;  // the residential node in use; null with 直连 (只走跳板)
    }

    /// <summary>What ip-api.com says about the IP a request came from (the overseas exit).</summary>
    sealed class IpType
    {
        public DateTime Time;
        public bool Ok;
        public string Ip = "", Country = "", Isp = "", As = "", Error = "";
        public bool Hosting, Proxy, Mobile;

        /// <summary>A data center, or listed as a proxy/VPN: sites may treat it as one.</summary>
        public bool Suspect { get { return Ok && (Hosting || Proxy); } }
    }

    /// <summary>
    /// What IPPure's public API (my.ippure.com/v1/info) says about the IP a request came
    /// from: its risk score, residential or data center, native or announced elsewhere.
    /// </summary>
    sealed class IpPure
    {
        public const int RiskyScore = 60;

        public DateTime Time;
        public bool Ok;
        public string ForIp = "";  // the overseas exit when it was looked up (keys the schedule)
        public string Ip = "", CountryCode = "", Country = "", Region = "", City = "", AsOrg = "", Error = "";
        public int Asn;
        public int Score = -1;     // 风险系数 0-100, larger is riskier; -1 when not given (IPPure skips IPv6)
        public bool Residential, Broadcast;

        public bool Risky { get { return Ok && Score >= RiskyScore; } }

        /// <summary>纯净 / 一般 / 高风险 for the score; "" without one.</summary>
        public string ScoreWord { get { return Score < 0 ? "" : Score < 30 ? L.T("纯净", "clean") : Score < RiskyScore ? L.T("一般", "fair") : L.T("高风险", "high risk"); } }

        /// <summary>City, region (the country is shown as a code elsewhere).</summary>
        public string Place
        {
            get
            {
                var parts = new List<string>();
                if (City.Length > 0) parts.Add(City);
                if (Region.Length > 0 && Region != City) parts.Add(Region);
                return string.Join(", ", parts);
            }
        }
    }

    /// <summary>
    /// What ip.net.coffee's Claude check (its /api/iprisk, the data behind ip.net.coffee/claude/)
    /// says about an IP: a trust score for Claude, and VPN / proxy / Tor / abuse flags.
    /// </summary>
    sealed class IpTrust
    {
        public const int RiskyScore = 50;  // below this the site says 中性 / 可疑

        public DateTime Time;
        public bool Ok;
        public string ForIp = "";          // the IP looked up (the overseas exit)
        public string CountryCode = "", Country = "", Region = "", City = "", AsOrg = "", Company = "", CompanyType = "", Error = "";
        public int Asn;
        public int Score = -1;             // trust_score 0-100, larger is more trusted; -1 when not given
        public bool? Residential;          // null when the site does not say
        public bool Datacenter, Vpn, Proxy, Tor, Crawler, Abuser, Mobile;

        public bool Risky { get { return Ok && Score >= 0 && Score < RiskyScore; } }

        /// <summary>The site's own words for the score.</summary>
        public string ScoreWord
        {
            get { return Score < 0 ? "" : Score >= 95 ? L.T("极度纯净", "very clean") : Score >= 80 ? L.T("纯净", "clean") : Score >= 50 ? L.T("良好", "good") : Score >= 25 ? L.T("中性", "neutral") : L.T("可疑", "suspicious"); }
        }

        /// <summary>VPN / 代理 / Tor / 爬虫 / 滥用记录: what the site flagged, or an empty list.</summary>
        public List<string> Flags
        {
            get
            {
                var f = new List<string>();
                if (Vpn) f.Add("VPN");
                if (Proxy) f.Add(L.T("代理", "proxy"));
                if (Tor) f.Add("Tor");
                if (Crawler) f.Add(L.T("爬虫", "crawler"));
                if (Abuser) f.Add(L.T("滥用记录", "abuse record"));
                return f;
            }
        }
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

        /// <summary>
        /// Which jump and which residential node overseas traffic uses now: the groups from Clash
        /// Verge's current profile (as 管理节点 reads it), the members from the running core.
        /// Only reads; null when the profile or the core cannot tell.
        /// </summary>
        public static RouteInfo Route()
        {
            string err;
            string path = ProfileEditor.CurrentProfilePath(out err);
            if (path == null || !File.Exists(path)) return null;
            ProfileEditor ed = ProfileEditor.Load(path);
            if (ed.Problem != null || string.IsNullOrEmpty(ed.ExitGroup)) return null;
            List<string> all;
            string now = Verge.GroupNow(ed.ExitGroup, out all);
            if (string.IsNullOrEmpty(now)) return null;
            string jg = ed.JumpProblem == null ? ed.JumpGroup : null;
            var r = new RouteInfo();
            if (jg != null && now == jg) r.Jump = Verge.GroupNow(jg, out all) ?? jg; // 直连: the jump group itself
            else if (ed.Jumps.Any(j => j.Name == now)) r.Jump = now;                   // an old-style jump node in the exit group
            else
            {
                r.Residential = now;
                if (ed.Chain && jg != null) r.Jump = Verge.GroupNow(jg, out all);
            }
            JumpEntry used = r.Jump == null ? null : ed.Jumps.FirstOrDefault(j => j.Name == r.Jump && j.IsProxy);
            if (used != null) r.JumpType = used.Type;
            return r;
        }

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
                    s.FirewallDetail = L.T("读取失败", "could not read");
                }
            }

            try { s.Wfp = ClashGuardWfp.Guard.Read(); }
            catch (Exception e)
            {
                s.Wfp = new ClashGuardWfp.State { Error = e.GetType().Name + " " + e.Message };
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
            try { s.OtherClients = CoreCheck.OtherProxyClients(); } catch { }
            try { s.ForeignProxy = CoreCheck.ForeignSystemProxy(); } catch { }

            ReadWatchdog(s);

            s.ChromeWebRtc = Browsers.Chrome;
            s.EdgeWebRtc = Browsers.Edge;
            s.ChromeInstalled = Browsers.Installed("chrome.exe");
            s.EdgeInstalled = Browsers.Installed("msedge.exe");
            List<string> ff = Browsers.FirefoxProfiles();
            s.FirefoxProfiles = ff.Count;
            s.FirefoxRelayOnly = Browsers.FirefoxRelayOnly(ff);
            s.DirectApps = DirectApps.Read();
            try { s.Folder = FolderAcl.Cached(); }
            catch (Exception e) { App.Log("folder acl: " + e.Message); }
            s.PauseUntil = ReadPause();
            s.VergeVersion = VergeVersion();
            return s;
        }

        /// <summary>When the pause in pause-until.txt ends (local time), or null.</summary>
        static DateTime? ReadPause()
        {
            try
            {
                if (!File.Exists(Paths.PauseFile)) return null;
                DateTime t;
                if (DateTime.TryParse(File.ReadAllText(Paths.PauseFile).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t))
                    return t.ToLocalTime();
                return DateTime.Now; // unreadable: the watchdog ends it at its next run
            }
            catch { return null; }
        }

        static string _vergeExe, _vergeVersion = "";
        static DateTime _vergeChecked;

        /// <summary>Clash Verge's version (clash-verge.exe's file version), looked up at most once a minute.</summary>
        static string VergeVersion()
        {
            if ((DateTime.Now - _vergeChecked).TotalSeconds < 60 && _vergeExe != null) return _vergeVersion;
            _vergeChecked = DateTime.Now;
            try
            {
                _vergeExe = Paths.FindClashVergeExe() ?? "";
                _vergeVersion = _vergeExe.Length > 0 ? (FileVersionInfo.GetVersionInfo(_vergeExe).FileVersion ?? "").Trim() : "";
            }
            catch (Exception e)
            {
                App.Log("clash verge version: " + e.Message);
                _vergeExe = "";
                _vergeVersion = "";
            }
            return _vergeVersion;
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
                string[] names = { L.T("域", "Domain"), L.T("专用", "Private"), L.T("公用", "Public") };
                for (int i = 0; i < ids.Length; i++)
                {
                    bool en = Convert.ToBoolean(GetProp(t, pol, "FirewallEnabled", ids[i]));
                    int outAct = Convert.ToInt32(GetProp(t, pol, "DefaultOutboundAction", ids[i]));
                    bool block = en && outAct == 0; // NET_FW_ACTION_BLOCK = 0
                    if (!block) allBlock = false;
                    if (sb.Length > 0) sb.Append(L.T("，", ", "));
                    sb.Append(names[i]).Append(en ? (outAct == 0 ? L.T("阻断", "block") : L.T("放行", "allow")) : L.T("防火墙关", "firewall off"));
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
        // Claude's own edge: these go through the Claude domain rules at the top, so this is
        // the address Claude really sees. Checked with the slow checks only (every 5 minutes).
        const string ClaudeUrl = "https://claude.ai/cdn-cgi/trace";
        const string ClaudeFallbackUrl = "https://www.anthropic.com/cdn-cgi/trace";
        // Residential or data center. Free, HTTP only; the request leaves through the overseas
        // exit, so ip-api.com learns nothing but that exit's IP, which every site sees anyway.
        const string IpTypeUrl = "http://ip-api.com/json/?fields=status,message,countryCode,isp,as,mobile,proxy,hosting,query";
        // IPPure's documented public API: the score, residential and native of the calling IP.
        // Like ip-api it learns only the overseas exit, which every site sees anyway.
        const string IpPureUrl = "https://my.ippure.com/v1/info";
        // ip.net.coffee's lookup behind its Claude check page; asked about the overseas exit only
        // (its page would also send the domestic IP, which this never does).
        const string IpTrustUrl = "https://ip.net.coffee/api/iprisk/";

        /// <param name="slow">also ask STUN servers and claude.ai (in parallel with the web checks)</param>
        /// <param name="known">the last type lookup; reused while the overseas IP stays the same</param>
        /// <param name="knownPure">the last IPPure lookup; reused the same way</param>
        /// <param name="knownTrust">the last ip.net.coffee lookup; reused the same way</param>
        /// <param name="knownDns">the last DNS leak test; run again with the slow checks when due (DnsLeak.Due), and at once when protection went on or off</param>
        /// <param name="force">立即检查: a DNS leak or failure is tested again at once</param>
        public static ExitState Exits(bool slow = true, IpType known = null, IpPure knownPure = null, IpTrust knownTrust = null, DnsState knownDns = null, bool force = false)
        {
            var st = new ExitState { Time = DateTime.Now, Guarded = DnsLeak.GuardOnNow() };
            Task<UdpState> stun = slow ? Task.Run(() => Stun.Check()) : null;
            Task<ExitInfo> claude = slow ? Task.Run(() =>
            {
                ExitInfo c = CheckOverseas(ClaudeUrl);
                return c.Ok ? c : CheckOverseas(ClaudeFallbackUrl);
            }) : null;
            st.Domestic = CheckDomestic();
            st.Overseas = CheckOverseas(OverseasUrl);
            if (!st.Overseas.Ok)
            {
                ExitInfo fb = CheckOverseas(OverseasFallbackUrl);
                if (fb.Ok) st.Overseas = fb;
            }
            st.Type = known;
            st.Pure = knownPure;
            st.Trust = knownTrust;
            st.Dns = knownDns;
            if (st.Overseas.Ok && !IsLeak(st))
            {
                string ip = st.Overseas.Ip;
                bool guarded = st.Guarded;
                bool flipped = knownDns != null && knownDns.Guarded != guarded;
                Task<DnsState> dns = (slow || flipped) && DnsLeak.Due(knownDns, ip, guarded, force) ? Task.Run(() => DnsLeak.Check(ip, guarded)) : null;
                bool pureDue = knownPure == null || Due(knownPure.ForIp, knownPure.Time, knownPure.Ok, ip);
                Task<IpPure> pure = pureDue ? Task.Run(() => CheckIpPure(ip)) : null;
                bool trustDue = knownTrust == null || Due(knownTrust.ForIp, knownTrust.Time, knownTrust.Ok, ip);
                Task<IpTrust> trust = trustDue ? Task.Run(() => CheckIpTrust(ip)) : null;
                if (TypeDue(known, ip))
                {
                    // A failed lookup keeps the last good answer for the same IP.
                    IpType t = CheckIpType();
                    st.Type = t.Ok || known == null || known.Ip != ip ? t : known;
                }
                if (pure != null)
                {
                    try
                    {
                        IpPure p = pure.Result;
                        st.Pure = p.Ok || knownPure == null || knownPure.ForIp != ip || !knownPure.Ok ? p : knownPure;
                    }
                    catch (Exception e) { App.Log("ippure: " + e.GetBaseException().Message); }
                }
                if (trust != null)
                {
                    try
                    {
                        IpTrust t = trust.Result;
                        st.Trust = t.Ok || knownTrust == null || knownTrust.ForIp != ip || !knownTrust.Ok ? t : knownTrust;
                    }
                    catch (Exception e) { App.Log("ip.net.coffee: " + e.GetBaseException().Message); }
                }
                if (dns != null)
                {
                    try
                    {
                        DnsState d = dns.Result;
                        // A failed test keeps the last good result for the same exit.
                        st.Dns = d.Ok || knownDns == null || knownDns.ForIp != ip || knownDns.Guarded != guarded || !knownDns.Ok ? d : knownDns;
                        if (d.Ok && (d.Leak || d.FakeIp != true))
                            App.Log("dns leak test: leak=" + d.Leak + " fakeIp=" + d.FakeIp + " servers=" + string.Join(",", d.Servers.Select(v => v.Country)));
                    }
                    catch (Exception e) { App.Log("dns leak test: " + e.GetBaseException().Message); }
                }
            }
            if (stun != null)
            {
                try { st.Udp = stun.Result; }
                catch (Exception e) { App.Log("stun: " + e.GetBaseException().Message); }
            }
            if (claude != null)
            {
                try { st.Claude = claude.Result; }
                catch (Exception e) { App.Log("claude trace: " + e.GetBaseException().Message); }
            }
            return st;
        }

        /// <summary>Look the type up for a new IP, once a day for the same one, and retry failures after 10 minutes.</summary>
        static bool TypeDue(IpType known, string ip)
        {
            return known == null || Due(known.Ip, known.Time, known.Ok, ip);
        }

        static bool Due(string lastIp, DateTime lastTime, bool lastOk, string ip)
        {
            if (lastIp != ip) return true;
            double age = (DateTime.Now - lastTime).TotalMinutes;
            return lastOk ? age >= 24 * 60 : age >= 10;
        }

        static IpPure CheckIpPure(string forIp)
        {
            var p = new IpPure { Time = DateTime.Now, ForIp = forIp };
            try
            {
                string body = HttpGet(IpPureUrl, 8000);
                p.Ip = JsonField(body, "ip");
                if (p.Ip.Length == 0) { p.Error = L.T("返回内容无法识别", "Unrecognized response"); return p; }
                p.Ok = true;
                p.CountryCode = JsonField(body, "countryCode");
                p.Country = JsonField(body, "country");
                p.Region = JsonField(body, "region");
                p.City = JsonField(body, "city");
                p.AsOrg = JsonField(body, "asOrganization");
                int n;
                if (int.TryParse(JsonField(body, "asn"), out n)) p.Asn = n;
                if (int.TryParse(JsonField(body, "fraudScore"), out n)) p.Score = Math.Max(0, Math.Min(100, n));
                p.Residential = JsonField(body, "isResidential") == "true";
                p.Broadcast = JsonField(body, "isBroadcast") == "true";
            }
            catch (Exception ex) { p.Error = Short(ex); }
            return p;
        }

        static IpTrust CheckIpTrust(string ip)
        {
            var t = new IpTrust { Time = DateTime.Now, ForIp = ip };
            try
            {
                string body = HttpGet(IpTrustUrl + Uri.EscapeDataString(ip), 10000);
                int n;
                if (!int.TryParse(JsonField(body, "trust_score"), out n) && JsonField(body, "cidr").Length == 0)
                {
                    t.Error = L.T("返回内容无法识别", "Unrecognized response");
                    return t;
                }
                t.Ok = true;
                if (int.TryParse(JsonField(body, "trust_score"), out n)) t.Score = Math.Max(0, Math.Min(100, n));
                t.CountryCode = JsonField(body, "countryCode").ToUpperInvariant();
                t.Country = JsonField(body, "country");
                t.Region = JsonField(body, "region");
                t.City = JsonField(body, "city");
                t.AsOrg = JsonField(body, "asOrganization");
                t.Company = JsonField(body, "company_name");
                t.CompanyType = JsonField(body, "company_type");
                if (int.TryParse(JsonField(body, "asn"), out n)) t.Asn = n;
                string res = JsonField(body, "isResidential");
                t.Residential = res == "true" ? true : res == "false" ? false : (bool?)null;
                t.Datacenter = JsonField(body, "is_datacenter") == "true";
                t.Vpn = JsonField(body, "is_vpn") == "true";
                t.Proxy = JsonField(body, "is_proxy") == "true";
                t.Tor = JsonField(body, "is_tor") == "true";
                t.Crawler = JsonField(body, "is_crawler") == "true";
                t.Abuser = JsonField(body, "is_abuser") == "true";
                t.Mobile = JsonField(body, "is_mobile") == "true";
            }
            catch (Exception ex) { t.Error = Short(ex); }
            return t;
        }

        static IpType CheckIpType()
        {
            var t = new IpType { Time = DateTime.Now };
            try
            {
                string body = HttpGet(IpTypeUrl, 8000);
                if (JsonField(body, "status") != "success")
                {
                    t.Error = JsonField(body, "message");
                    if (t.Error.Length == 0) t.Error = L.T("返回内容无法识别", "Unrecognized response");
                    return t;
                }
                t.Ok = true;
                t.Ip = JsonField(body, "query");
                t.Country = JsonField(body, "countryCode");
                t.Isp = JsonField(body, "isp");
                t.As = JsonField(body, "as");
                t.Hosting = JsonField(body, "hosting") == "true";
                t.Proxy = JsonField(body, "proxy") == "true";
                t.Mobile = JsonField(body, "mobile") == "true";
            }
            catch (Exception ex) { t.Error = Short(ex); }
            return t;
        }

        /// <summary>A string or literal field of a flat JSON object ("" when missing).</summary>
        static string JsonField(string json, string name)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*(?:\"((?:[^\"\\\\]|\\\\.)*)\"|([A-Za-z0-9.+-]+))");
            if (!m.Success) return "";
            if (m.Groups[2].Success) return m.Groups[2].Value;
            return Regex.Unescape(m.Groups[1].Value);
        }

        static ExitInfo CheckDomestic()
        {
            var e = new ExitInfo();
            try
            {
                string body = HttpGet(DomesticUrl, 8000);
                Match ip = Regex.Match(body, @"\b\d{1,3}(?:\.\d{1,3}){3}\b");
                if (!ip.Success) { e.Error = L.T("返回内容无法识别", "Unrecognized response"); return e; }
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
                if (!ip.Success) { e.Error = L.T("返回内容无法识别", "Unrecognized response"); return e; }
                e.Ok = true;
                e.Ip = ip.Groups[1].Value;
                e.Country = loc.Success ? loc.Groups[1].Value : "";
                e.Where = e.Country;
            }
            catch (Exception ex) { e.Error = Short(ex); }
            return e;
        }

        public static string HttpGet(string url, int timeoutMs)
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

        public static string Short(Exception ex)
        {
            var we = ex as WebException;
            if (we != null)
            {
                switch (we.Status)
                {
                    case WebExceptionStatus.Timeout: return L.T("超时", "timed out");
                    case WebExceptionStatus.NameResolutionFailure: return L.T("域名解析失败", "DNS lookup failed");
                    case WebExceptionStatus.ConnectFailure: return L.T("连接失败", "connection failed");
                    case WebExceptionStatus.ConnectionClosed:
                    case WebExceptionStatus.ReceiveFailure:
                    case WebExceptionStatus.SendFailure: return L.T("连接被断开", "connection dropped");
                    case WebExceptionStatus.TrustFailure:
                    case WebExceptionStatus.SecureChannelFailure: return L.T("TLS 失败", "TLS failed");
                    case WebExceptionStatus.ProtocolError:
                        var r = we.Response as HttpWebResponse;
                        return r != null ? "HTTP " + (int)r.StatusCode : L.T("HTTP 错误", "HTTP error");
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

        /// <summary>
        /// The overseas STUN server that saw the real IP (what a domestic STUN server or
        /// myip sees), or an address other than the residential exit; null when none did.
        /// No answer at all is fine: overseas UDP is refused (the residential is TCP only).
        /// </summary>
        public static StunReply UdpLeak(ExitState x)
        {
            if (x == null || x.Udp == null) return null;
            var real = new HashSet<string>(x.Udp.Domestic.Where(d => d.Ok).Select(d => d.Mapped));
            if (x.Domestic != null && x.Domestic.Ok) real.Add(x.Domestic.Ip);
            string residential = x.Overseas != null && x.Overseas.Ok && x.Overseas.Country != "CN" ? x.Overseas.Ip : null;
            return x.Udp.Overseas.FirstOrDefault(o => o.Ok && (real.Contains(o.Mapped) || (residential != null && o.Mapped != residential)));
        }

        /// <summary>
        /// claude.ai saw a mainland address or the real IP: the Claude rules at the top of the
        /// profile do not lead to the residential exit, even when everything else does.
        /// </summary>
        public static bool ClaudeLeak(ExitState x)
        {
            if (x == null || x.Claude == null || !x.Claude.Ok) return false;
            if (x.Claude.Country == "CN") return true;
            if (x.Domestic != null && x.Domestic.Ok && x.Domestic.Ip == x.Claude.Ip) return true;
            return x.Udp != null && x.Udp.Domestic.Any(d => d.Ok && d.Mapped == x.Claude.Ip);
        }

        /// <summary>The type lookup is about the overseas exit in use now (not one from before a switch).</summary>
        public static IpType CurrentType(ExitState x)
        {
            if (x == null || x.Type == null || x.Overseas == null || !x.Overseas.Ok) return null;
            return x.Type.Ok && x.Type.Ip != x.Overseas.Ip ? null : x.Type;
        }

        /// <summary>The IPPure lookup made for the overseas exit in use now.</summary>
        public static IpPure CurrentPure(ExitState x)
        {
            if (x == null || x.Pure == null || x.Overseas == null || !x.Overseas.Ok) return null;
            return x.Pure.ForIp == x.Overseas.Ip ? x.Pure : null;
        }

        /// <summary>The ip.net.coffee lookup made for the overseas exit in use now.</summary>
        public static IpTrust CurrentTrust(ExitState x)
        {
            if (x == null || x.Trust == null || x.Overseas == null || !x.Overseas.Ok) return null;
            return x.Trust.ForIp == x.Overseas.Ip ? x.Trust : null;
        }

        /// <summary>The DNS leak test made for the overseas exit in use now.</summary>
        public static DnsState CurrentDns(ExitState x)
        {
            if (x == null || x.Dns == null || x.Overseas == null || !x.Overseas.Ok) return null;
            return x.Dns.ForIp == x.Overseas.Ip && x.Dns.Guarded == x.Guarded ? x.Dns : null;
        }

        /// <summary>
        /// Why sites may not treat the exit as a home connection (ip-api.com, IPPure and
        /// ip.net.coffee), as one clause; null when none says so.
        /// </summary>
        public static string QualityConcern(ExitState x)
        {
            var why = new List<string>();
            IpType type = CurrentType(x);
            if (type != null && type.Suspect) why.Add(L.T("ip-api.com 将其识别为", "ip-api.com sees it as ") + (type.Hosting ? L.T("机房 IP", "a datacenter IP") : L.T("代理 / VPN", "a proxy / VPN")));
            IpPure pure = CurrentPure(x);
            if (pure != null && pure.Ok && pure.Ip == pure.ForIp)
            {
                if (!pure.Residential) why.Add(L.T("IPPure 将其识别为机房 IP", "IPPure sees it as a datacenter IP"));
                if (pure.Risky) why.Add(L.T("IPPure 风险系数 ", "IPPure risk score ") + pure.Score + L.T("（", " (") + pure.ScoreWord + L.T("）", ")"));
            }
            IpTrust trust = CurrentTrust(x);
            if (trust != null && trust.Risky) why.Add(L.T("ip.net.coffee 的 Claude 信任评分仅为 ", "ip.net.coffee gives a Claude trust score of only ") + trust.Score + L.T("（", " (") + trust.ScoreWord + L.T("）", ")"));
            return why.Count == 0 ? null : string.Join(L.T("，", ", "), why);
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
                v.State = Overall.Checking; v.Severity = Severity.Neutral; v.Headline = L.T("正在检查…", "Checking…");
                return v;
            }
            bool leak = IsLeak(x);

            if (!l.Deployed)
            {
                v.State = Overall.NotDeployed; v.Severity = Severity.Neutral;
                v.Headline = L.T("尚未开启断网保护", "Protection is not set up yet");
                v.Advice = L.T("点击「开始部署」，按向导的步骤完成配置，约需 10 分钟。\n恢复到部署前之后如需重新开启，同样点击「开始部署」。", "Click Start setup and follow the wizard; it takes about 10 minutes.\nAfter restoring the pre-install state, click Start setup again to turn it back on.");
                if (leak) v.Advice = L.T("海外网站目前看到的是国内 IP。\n", "Overseas sites see the domestic IP right now.\n") + v.Advice;
                return v;
            }
            if (l.OffFlag)
            {
                v.State = Overall.Off; v.Severity = Severity.Warn;
                v.Headline = L.T("断网保护已关闭", "Protection is off");
                v.Advice = L.T("此时代理一旦断开，程序会直接使用真实 IP 联网。\n用完后请重新打开「断网保护」开关。", "Programs now use your real IP as soon as the proxy drops.\nSwitch Protection back on when you are done.");
                if (leak) v.Advice = L.T("海外网站目前看到的是国内 IP（真实 IP）。\n", "Overseas sites see the domestic IP (your real IP) right now.\n") + v.Advice;
                return v;
            }
            if (l.Paused)
            {
                v.State = Overall.Off; v.Severity = Severity.Warn;
                v.Headline = PauseHeadline(l.PauseUntil.Value);
                v.Advice = L.T("暂停期间，代理一旦断开，程序会直接使用真实 IP 联网。\n", "While paused, programs use your real IP as soon as the proxy drops.\n") +
                           ((DateTime.Now - l.PauseUntil.Value).TotalMinutes > 3
                               ? L.T("自愈任务没有按时恢复保护：请点击「立即恢复」。", "The watchdog did not bring protection back on time: click Resume now.")
                               : L.T("到时间后自愈任务会自动恢复保护（最多晚 1 分钟），也可以随时点击「立即恢复」。",
                                     "The watchdog turns it back on by then (at most a minute late). You can also click Resume now at any time."));
                if (leak) v.Advice = L.T("海外网站目前看到的是国内 IP（真实 IP）。\n", "Overseas sites currently see your domestic (real) IP.\n") + v.Advice;
                return v;
            }
            // Unreadable is not the same as open: judge by the other signals instead of alarming.
            if (l.KillSwitchMissing)
            {
                v.State = Overall.Abnormal; v.Severity = Severity.Bad;
                v.Headline = L.T("保护异常：断网保护的过滤规则缺失", "Protection fault: the protection filters are missing");
                v.Advice = L.T("自愈任务每分钟检查并补全一次。如果 2 分钟后仍是这样，请关闭再重新开启「断网保护」。", "The watchdog checks and repairs them every minute. If it is still like this after 2 minutes, turn Protection off and on again.");
                return v;
            }
            if (leak)
            {
                v.State = Overall.Leak; v.Severity = Severity.Bad;
                v.Headline = L.T("检测到泄漏：海外网站看到的是国内 IP", "Leak: overseas sites see the domestic IP");
                v.Advice = L.T("请暂时不要登录重要账号。点击「导出诊断包」，并将诊断包提交到 GitHub Issues。", "Hold off on signing in to important accounts. Click Export diagnostics and send the package to GitHub Issues.");
                return v;
            }
            if (ClaudeLeak(x))
            {
                v.State = Overall.Leak; v.Severity = Severity.Bad;
                v.Headline = L.T("检测到泄漏：Claude 看到的是国内 IP", "Leak: Claude sees the domestic IP");
                v.Advice = L.T("Claude 的流量没有经过住宅出口（其他海外网站正常）。请暂时不要登录 Claude。\n", "Claude's traffic does not go through the residential exit (other overseas sites are fine). Hold off on signing in to Claude.\n") +
                           L.T("打开「管理节点」，点击「保存并生效」重新写入规则；如果仍然如此，请导出诊断包并提交到 GitHub Issues。", "Open Nodes and click Save and apply to write the rules again. If it stays like this, export diagnostics and send them to GitHub Issues.");
                return v;
            }
            StunReply udpLeak = UdpLeak(x);
            if (udpLeak != null)
            {
                bool real = (x.Domestic != null && x.Domestic.Ok && x.Domestic.Ip == udpLeak.Mapped) ||
                            x.Udp.Domestic.Any(d => d.Mapped == udpLeak.Mapped);
                v.State = Overall.Leak; v.Severity = Severity.Bad;
                v.Headline = L.T("检测到泄漏：海外网站走 UDP 看到的是", "Leak: over UDP, overseas sites see ") + (real ? L.T("真实 IP", "the real IP") : L.T("非住宅 IP", "a non-residential IP"));
                v.Advice = L.T("QUIC（HTTP/3）、WebRTC 等 UDP 流量绕过了住宅出口。请暂时不要登录重要账号。\n", "UDP traffic such as QUIC (HTTP/3) and WebRTC goes around the residential exit. Hold off on signing in to important accounts.\n") +
                           L.T("打开「管理节点」：配置缺少 UDP 防泄漏规则时会自动补上，点击「保存并生效」即可。如果补上后仍然如此，请导出诊断包并提交到 GitHub Issues。", "Open Nodes: missing UDP leak rules are added there; click Save and apply. If it stays like this afterwards, export diagnostics and send them to GitHub Issues.");
                return v;
            }
            DnsState dns = CurrentDns(x);
            if (dns != null && dns.Leak)
            {
                v.State = Overall.Leak; v.Severity = Severity.Bad;
                v.Headline = L.T("检测到泄漏：DNS 查询经过了国内服务器", "Leak: DNS queries go through domestic servers");
                v.Advice = L.T("IP 没有泄漏，但国内的 DNS 服务器能看到你访问了哪些网站，网站也能判断出 DNS 在国内。\n", "The IP does not leak, but domestic DNS servers see which sites you visit, and sites can tell your DNS is domestic.\n") +
                           L.T("请在 Clash Verge 中确认「DNS 覆写」已关闭，再打开「管理节点」点击「保存并生效」；如果仍然如此，请导出诊断包并提交到 GitHub Issues。", "Make sure DNS override is off in Clash Verge, then open Nodes and click Save and apply. If it stays like this, export diagnostics and send them to GitHub Issues.");
                return v;
            }
            if (!l.ServiceRunning || !l.TunUp)
            {
                v.State = Overall.TunDown; v.Severity = Severity.Warn;
                v.Headline = l.ServiceRunning ? L.T("虚拟网卡（TUN）未连接", "The virtual adapter (TUN) is not connected") : L.T("Clash Verge 服务未运行", "The Clash Verge service is not running");
                v.Advice = L.T("目前所有程序都无法联网，这是断网保护在起作用，不会泄漏 IP。\n", "No program can get online right now. That is protection at work, and the IP does not leak.\n") +
                           L.T("请打开 Clash Verge → 设置 → 虚拟网卡模式，确认已开启；如提示安装服务，点击「安装服务」。", "Open Clash Verge → Settings → TUN mode and make sure it is on; if it asks to install the service, click Install service.") +
                           OthersAdvice(l, "\n");
                return v;
            }
            if (x != null && x.Domestic != null && x.Overseas != null && !x.Domestic.Ok && !x.Overseas.Ok && overseasFailStreak >= 2)
            {
                v.State = Overall.AllDown; v.Severity = Severity.Warn;
                v.Headline = L.T("国内外网站均无法连接", "Neither domestic nor overseas sites can be reached");
                v.Advice = OthersAdvice(l, "") ?? "";
                v.Advice += (v.Advice.Length > 0 ? "\n" : "") + L.T("Clash Verge 内核可能已停止响应：请在 Clash Verge 中重启内核，或退出后重新打开。\n断网保护仍在生效，不会泄漏 IP。", "The Clash Verge core may have stopped responding: restart the core in Clash Verge, or quit and open it again.\nProtection is still on, and the IP does not leak.");
                return v;
            }
            if (x != null && x.Overseas != null && !x.Overseas.Ok && overseasFailStreak >= 2)
            {
                v.State = Overall.OverseasDown; v.Severity = Severity.Warn;
                v.Headline = L.T("海外网站无法连接", "Overseas sites cannot be reached");
                v.Advice = OthersAdvice(l, "") ?? "";
                v.Advice += (v.Advice.Length > 0 ? "\n" : "") + L.T("跳板节点或住宅代理可能不可用（或住宅已到期）。断网保护正常，不会泄漏真实 IP。\n请在「管理节点」中更换跳板或住宅，或检查住宅代理的状态。", "The jump node or the residential proxy may be down (or the residential has expired). Protection works, and the real IP does not leak.\nChange the jump or the residential in Nodes, or check the residential proxy's status.");
                return v;
            }

            v.State = Overall.Protected;
            v.Severity = Severity.Good;
            v.Headline = L.T("保护中", "Protected");
            if (x == null || x.Overseas == null) v.Advice = L.T("正在检查出口 IP…", "Checking the exit IP…");
            else if (!x.Overseas.Ok) v.Advice = L.T("海外检测失败一次，正在复查…", "One overseas check failed; checking again…");
            else v.Advice = L.T("海外出口 ", "Overseas exit ") + x.Overseas.Country + " " + x.Overseas.Ip;

            string concern = QualityConcern(x);
            if (concern != null)
            {
                v.Severity = Severity.Info;
                v.Advice += "\n" + concern + L.T("，网站可能也会这样判断。如果使用的是住宅，请咨询服务商，或在「管理节点」中更换；直连（只经跳板）时这属于正常现象（跳板通常是机房 IP）。", "; sites may judge it the same way. With a residential, ask the provider or change it in Nodes. Going direct (through the jump only), this is normal: jumps usually have datacenter IPs.");
            }
            if (l.KillSwitchReadError != null)
            {
                v.Severity = Severity.Info;
                v.Advice += L.T("\n无法读取断网保护规则的状态（", "\nThe protection filters cannot be read (") + l.KillSwitchReadError + L.T("），目前根据其他检测结果判断。", "); the state is judged from the other checks for now.");
            }
            else if (l.LegacyFirewall && !(l.Wfp != null && l.Wfp.On))
            {
                v.Severity = Severity.Info;
                v.Advice += L.T("\n当前仍在使用旧版的防火墙方案。关闭再重新开启「断网保护」，即可切换到新的 WFP 方案。", "\nThe old firewall scheme is still in use. Turn Protection off and on again to move to the new WFP scheme.");
            }
            else if (l.WatchdogFailed)
            {
                v.Severity = Severity.Info;
                v.Advice += L.T("\n自愈任务上次运行出错，详情见诊断包。", "\nThe watchdog's last run hit an error; the diagnostics have the details.");
            }
            else if (WatchdogStale(l))
            {
                v.Severity = Severity.Info;
                v.Advice += L.T("\n自愈任务已超过 ", "\nThe watchdog has not run for more than ") + WatchdogStaleMinutes + L.T(" 分钟未运行：请先运行普通验收；如需重新部署，关闭再重新开启「断网保护」即可。", " minutes: run the acceptance first. To set it up again, turn Protection off and on again.");
            }
            string others = OthersAdvice(l, "");
            if (others != null)
            {
                v.Severity = Severity.Info;
                v.Advice += "\n" + others;
            }
            List<string> missing = l.MissingDirectApps;
            if (missing.Count > 0)
            {
                v.Severity = Severity.Info;
                v.Advice += "\n" + MissingDirectText(missing);
            }
            if (l.Folder != null && l.Folder.Writers.Count > 0)
            {
                v.Severity = Severity.Info;
                v.Advice += "\n" + FolderText(l.Folder);
            }
            return v;
        }

        /// <summary>
        /// Another proxy client runs, or the system proxy points away from Clash Verge: with protection on,
        /// that client's own traffic is blocked, and its TUN or system proxy takes other programs' traffic
        /// with it, so they lose the network (or, before protection, it fights Clash Verge's TUN). Null when
        /// neither; else the advice, after <paramref name="lead"/>.
        /// </summary>
        public static string OthersAdvice(LocalState l, string lead)
        {
            string what = l.OtherClients.Count > 0
                ? string.Join(L.T("、", ", "), l.OtherClients) + L.T(" 正在运行", (l.OtherClients.Count > 1 ? " are" : " is") + " running")
                : l.ForeignProxy != null ? L.T("系统代理指向 ", "The system proxy points to ") + l.ForeignProxy + L.T("（不是 Clash Verge 的 7897）", " (not Clash Verge's 7897)") : null;
            if (what == null) return null;
            return lead + what + L.T("：这类代理软件的虚拟网卡和系统代理会抢走其他程序的流量，开着断网保护时它们自己的流量又会被拦截，所以会出现时有时无的断网。",
                                     ": such proxy software takes other programs' traffic with its virtual adapter and system proxy, and with protection on its own traffic is blocked, so the network comes and goes.") +
                   (l.OtherClients.Count > 0
                       ? L.T("请右键托盘图标退出这类软件，并在它的设置中关闭开机自启（v2rayN：设置 → 参数设置 → 开机启动）。", " Quit it from its tray icon, and turn off its start at login in its settings (v2rayN: Settings → Option settings → Start at login).")
                       : L.T("请在 Windows 设置 → 网络和 Internet → 代理中关闭「使用代理服务器」。", " Turn off Use a proxy server in Windows Settings → Network & internet → Proxy."));
        }

        /// <summary>"断网保护已暂停，16:30 自动恢复", or that it is coming back once the time has passed.</summary>
        public static string PauseHeadline(DateTime until)
        {
            if (until <= DateTime.Now) return L.T("暂停结束，正在恢复断网保护…", "Pause over, turning protection back on…");
            return L.T("断网保护已暂停，" + until.ToString("HH:mm") + " 自动恢复", "Protection paused until " + until.ToString("HH:mm"));
        }

        /// <summary>"还剩 23 分钟" / "1 小时 5 分钟".</summary>
        public static string PauseLeft(DateTime until)
        {
            int min = (int)Math.Ceiling(Math.Max(0, (until - DateTime.Now).TotalMinutes));
            if (min >= 60)
                return L.T("还剩 " + min / 60 + " 小时" + (min % 60 > 0 ? " " + min % 60 + " 分钟" : ""),
                           min / 60 + " h" + (min % 60 > 0 ? " " + min % 60 + " min" : "") + " left");
            return L.T("还剩 " + min + " 分钟", min + " min left");
        }

        /// <summary>The direct programs whose file is gone, and what to do.</summary>
        public static string MissingDirectText(List<string> missing)
        {
            return L.T("直连程序 ", "The direct program ") + string.Join(L.T("、", ", "), missing.Take(3).Select(p => L.T("「", "\"") + Path.GetFileName(p) + L.T("」", "\""))) + (missing.Count > 3 ? L.T(" 等", " etc.") : "") +
                   L.T(" 的文件已不存在（可能更新后换了位置），目前不能直连。请在概览的「直连程序」中点击「重新选择」。", " no longer exists (an update may have moved it), so it cannot go direct now. Click Choose again under Direct programs on the overview.");
        }

        /// <summary>Other accounts can change the program folder, and what to do.</summary>
        public static string FolderText(FolderAcl.Result f)
        {
            return L.T("其他账户（", "Other accounts (") + string.Join(L.T("、", ", "), f.Writers.Take(3)) + (f.Writers.Count > 3 ? L.T(" 等", " etc.") : "") + L.T("）也能修改程序文件夹 ", ") can change the program folder ") + f.Dir +
                   L.T("，而 ClashGuard 会以管理员身份运行其中的脚本。请在「设置」中点击「收紧权限」。", ", and ClashGuard runs its scripts as administrator. Click Tighten in Settings.");
        }
    }
}
