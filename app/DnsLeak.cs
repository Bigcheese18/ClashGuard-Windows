using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ClashGuard
{
    /// <summary>A DNS server that looked up the test names (as bash.ws saw it).</summary>
    sealed class DnsServer
    {
        public string Ip = "", Country = "", CountryName = "", Org = "";
    }

    /// <summary>
    /// The DNS leak check: whether this PC's own resolver is answered by Clash (fake-ip),
    /// and which DNS servers looked up names that a program here connected to.
    /// </summary>
    sealed class DnsState
    {
        public DateTime Time;
        public string ForIp = "";         // the overseas exit when it ran
        /// <summary>
        /// Protection (the WFP filters) was on when it ran. Without it Windows also asks the router's DNS,
        /// so a test from before protection went on says nothing about now (issue #4).
        /// </summary>
        public bool Guarded;
        public bool? FakeIp;              // the system resolver answered from 198.18.0.0/15; null when it gave no answer
        public string FakeIpAnswer = "";  // what it answered (or why not)
        public bool Ok;                   // the leak test ran and returned its list
        public string Error = "";
        public string SeenIp = "";        // the address bash.ws saw the requests come from
        public List<DnsServer> Servers = new List<DnsServer>();

        /// <summary>A server in mainland China looked the names up: a domestic resolver sees the sites visited.</summary>
        public bool Leak { get { return Ok && Servers.Any(s => s.Country == "CN"); } }
    }

    /// <summary>
    /// DNS leak test through the TUN, like the ones on leak test sites. bash.ws (the public
    /// service behind the common dnsleaktest scripts) hands out an id; names under
    /// &lt;id&gt;.bash.ws are answered by its own name servers, which note every DNS server
    /// that asked. A few requests to such names go out like any program's, then bash.ws
    /// lists those servers. With Clash's fake-ip the name travels to the proxy and is
    /// resolved there: the servers should be on the exit's side, never in China. Like the
    /// IP checks, bash.ws sees only the overseas exit.
    /// </summary>
    static class DnsLeak
    {
        const string IdUrl = "https://bash.ws/id";
        const string ResultUrl = "https://bash.ws/dnsleak/test/";

        public static DnsState Check(string forIp, bool guarded)
        {
            var d = new DnsState { Time = DateTime.Now, ForIp = forIp ?? "", Guarded = guarded };
            CheckFakeIp(d);
            try
            {
                string id = Probe.HttpGet(IdUrl, 8000).Trim();
                if (!Regex.IsMatch(id, "^[0-9a-zA-Z]{6,64}$")) { d.Error = L.T("返回内容无法识别", "Unrecognized response"); return d; }
                // The names only have to be looked up: the answers do not matter.
                Task[] asks = Enumerable.Range(1, 3).Select(i => Task.Run(() =>
                {
                    try { Probe.HttpGet("http://" + i + "." + id + ".bash.ws/", 6000); } catch { }
                })).ToArray();
                Task.WaitAll(asks, 10000);
                System.Threading.Thread.Sleep(1000); // its name servers report shortly after the lookups
                string json = Probe.HttpGet(ResultUrl + id + "?json", 10000);
                var list = new JavaScriptSerializer().DeserializeObject(json) as object[];
                if (list == null) { d.Error = L.T("返回内容无法识别", "Unrecognized response"); return d; }
                foreach (object o in list)
                {
                    var e = o as Dictionary<string, object>;
                    if (e == null) continue;
                    Func<string, string> get = k => { object v; return e.TryGetValue(k, out v) && v != null ? v.ToString().Trim() : ""; };
                    string type = get("type");
                    if (type == "ip") d.SeenIp = get("ip");
                    else if (type == "dns")
                        d.Servers.Add(new DnsServer
                        {
                            Ip = get("ip"), Country = get("country").ToUpperInvariant(), CountryName = get("country_name"),
                            Org = get("org").Length > 0 ? get("org") : get("asn"),
                        });
                }
                d.Ok = true;
            }
            catch (Exception ex) { d.Error = Probe.Short(ex); }
            return d;
        }

        /// <summary>
        /// A made-up name through the system resolver: with the TUN's DNS hijack, Clash answers
        /// from its fake-ip range (198.18.0.0/15) and the query never leaves this PC.
        /// </summary>
        static void CheckFakeIp(DnsState d)
        {
            string name = "cg" + Guid.NewGuid().ToString("N").Substring(0, 10) + ".example.com";
            try
            {
                Task<IPAddress[]> t = Dns.GetHostAddressesAsync(name);
                if (!t.Wait(5000)) { d.FakeIpAnswer = L.T("超时", "timed out"); return; }
                IPAddress[] a = t.Result.Where(x => x.AddressFamily == AddressFamily.InterNetwork).ToArray();
                if (a.Length == 0) { d.FakeIpAnswer = L.T("没有地址", "no address"); return; }
                byte[] b = a[0].GetAddressBytes();
                d.FakeIp = b[0] == 198 && (b[1] == 18 || b[1] == 19);
                d.FakeIpAnswer = a[0].ToString();
            }
            catch (Exception ex)
            {
                Exception inner = ex.GetBaseException();
                d.FakeIpAnswer = inner is SocketException ? L.T("解析失败", "lookup failed") : inner.GetType().Name;
            }
        }

        /// <summary>
        /// Run again: the exit changed, protection went on or off, a leak or a failure is waiting to clear
        /// (at once on 立即检查, else after 5 minutes), or 30 minutes passed.
        /// </summary>
        public static bool Due(DnsState known, string ip, bool guarded, bool force)
        {
            if (known == null || known.ForIp != ip || known.Guarded != guarded) return true;
            double age = (DateTime.Now - known.Time).TotalMinutes;
            if (!known.Ok || known.Leak || known.FakeIp != true) return force || age >= 5;
            return age >= 30;
        }

        /// <summary>Protection is on now: the WFP filters are in place.</summary>
        public static bool GuardOnNow()
        {
            try { return ClashGuardWfp.Guard.Read().On; }
            catch { return false; }
        }
    }
}
