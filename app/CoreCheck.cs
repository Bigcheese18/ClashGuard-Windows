using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ClashGuard
{
    /// <summary>Checks used by the wizard: profile validation with mihomo, and TUN readiness.</summary>
    static class CoreCheck
    {
        /// <summary>verge-mihomo.exe next to clash-verge.exe, or null.</summary>
        public static string FindCore()
        {
            string gui = Paths.FindClashVergeExe();
            if (gui == null) return null;
            string core = Path.Combine(Path.GetDirectoryName(gui), "verge-mihomo.exe");
            return File.Exists(core) ? core : null;
        }

        /// <summary>
        /// Runs "verge-mihomo -t" on the profile: parses everything, including node
        /// fields (a bad REALITY key or cipher fails here), without starting anything.
        /// Returns null when the profile is fine, otherwise the core's message.
        /// Throws when the check itself cannot run (caller treats that as "skipped").
        /// </summary>
        public static string Validate(string profilePath)
        {
            string core = FindCore();
            if (core == null) throw new InvalidOperationException(L.T("没找到 verge-mihomo.exe", "verge-mihomo.exe not found"));
            // Private home dir with the geo databases, so the test never touches
            // Clash Verge's own data dir and does not need to download anything.
            string home = Path.Combine(Paths.DataDir, "core-test");
            Directory.CreateDirectory(home);
            foreach (string f in new[] { "geosite.dat", "geoip.dat", "Country.mmdb", "ASN.mmdb" })
            {
                string src = Path.Combine(Paths.VergeDataDir, f);
                string dst = Path.Combine(home, f);
                if (File.Exists(src) && !File.Exists(dst)) File.Copy(src, dst);
            }
            var psi = new ProcessStartInfo(core, "-d \"" + home + "\" -f \"" + profilePath + "\" -t")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            using (Process p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                string output = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(60000))
                {
                    try { p.Kill(); } catch { }
                    throw new System.TimeoutException(L.T("内核校验超时", "The core check timed out"));
                }
                output += err.Result;
                if (output.Contains("test is successful")) return null;
                Match m = Regex.Matches(output, "level=(?:error|fatal) msg=\"([^\"]*)\"").Cast<Match>().LastOrDefault();
                string msg = m != null ? m.Groups[1].Value : output.Trim().Split('\n').LastOrDefault() ?? L.T("未知错误", "Unknown error");
                // Shown only in the wizard on this machine; never logged.
                return msg.Length > 300 ? msg.Substring(0, 300) + "…" : msg;
            }
        }

        public sealed class Readiness
        {
            public bool Service, Tun, Port, Rules, Egress;
            /// <summary>The config the core runs has ClashGuard's Overseas group: Clash Verge loaded the profile written for it.</summary>
            public bool Loaded;
            /// <summary>clash-verge.exe runs. The core keeps running without it, but a newly written profile only loads when it starts.</summary>
            public bool Gui;
            public string EgressDetail = "";
            /// <summary>Why the rule sets are still missing: the core's error from the last retry, or "".</summary>
            public string RulesDetail = "";
            public bool All { get { return Service && Tun && Port && Loaded && Rules && Egress; } }
        }

        /// <summary>What deploy.ps1's preflight needs: the service, the TUN, port 7897, rule mode and a working egress.</summary>
        public static Readiness Ready()
        {
            var r = new Readiness();
            try
            {
                using (var sc = new ServiceController("clash_verge_service"))
                    r.Service = sc.Status == ServiceControllerStatus.Running;
            }
            catch { }
            try
            {
                r.Tun = NetworkInterface.GetAllNetworkInterfaces()
                    .Any(n => string.Equals(n.Name, "Meta", StringComparison.OrdinalIgnoreCase) && n.OperationalStatus == OperationalStatus.Up);
            }
            catch { }
            try
            {
                r.Port = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == 7897);
            }
            catch { }
            try
            {
                r.Rules = RulesDownloaded();
            }
            catch { }
            r.Loaded = ProfileLoaded();
            try
            {
                Process[] gui = Process.GetProcessesByName("clash-verge");
                r.Gui = gui.Length > 0;
                foreach (Process x in gui) x.Dispose();
            }
            catch { }
            if (r.Service && r.Tun)
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create("https://www.google.com/generate_204");
                    req.Proxy = null;
                    req.Timeout = 10000;
                    req.ReadWriteTimeout = 10000;
                    req.KeepAlive = false;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        r.Egress = (int)resp.StatusCode == 204 || (int)resp.StatusCode == 200;
                        r.EgressDetail = "HTTP " + (int)resp.StatusCode;
                    }
                }
                catch (WebException e)
                {
                    r.EgressDetail = e.Status == WebExceptionStatus.Timeout ? L.T("超时", "timed out") : e.Status.ToString();
                }
                catch (Exception e) { r.EgressDetail = e.GetType().Name; }
            }
            return r;
        }

        /// <summary>
        /// The config Clash Verge last generated for the core (clash-verge.yaml, from its current profile) has
        /// ClashGuard's Overseas group. False when Clash Verge could not read profiles.yaml and runs with no
        /// profile, or has not restarted since the profile was written. True when the file is missing (an
        /// unknown Clash Verge layout: the overseas test and the rule sets still tell).
        /// </summary>
        public static bool ProfileLoaded()
        {
            try
            {
                string f = Path.Combine(Paths.VergeDataDir, "clash-verge.yaml");
                if (!File.Exists(f)) return true;
                return File.ReadLines(f, Encoding.UTF8).Any(l => OverseasGroup.IsMatch(l));
            }
            catch { return true; }
        }

        static readonly Regex OverseasGroup = new Regex(@"^\s*-\s*name:\s*[""']?Overseas[""']?\s*$");

        /// <summary>Both Loyalsoldier rule sets are in Clash Verge's ruleset folder.</summary>
        public static bool RulesDownloaded()
        {
            try
            {
                string dir = Path.Combine(Paths.VergeDataDir, "ruleset");
                return Directory.Exists(dir) &&
                       Directory.GetFiles(dir, "loyalsoldier-*.yaml").Count(f => new FileInfo(f).Length > 100) >= 2;
            }
            catch { return false; }
        }

        // ------------------------------------------------------------ other proxy software

        // Proxy clients whose own TUN and system proxy take the traffic away from Clash Verge
        // (seen: v2rayN with sing-box's TUN and xray). Before deploy they make the wizard's
        // 服务和 TUN checks fail (rule sets not downloaded, no egress); deploy.ps1 stops them
        // only at 开启保护, after those checks.
        static readonly string[] OtherTokens = { "v2rayn", "v2ray", "xray", "sing-box", "nekoray", "nekobox", "hiddify", "clash", "mihomo", "shadowsocks", "netch" };

        const string InternetSettings = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

        static bool IsOurs(string n)
        {
            return n.StartsWith("clash-verge", StringComparison.Ordinal) || n.StartsWith("verge-mihomo", StringComparison.Ordinal) || n == "clashguard";
        }

        /// <summary>Running proxy clients other than Clash Verge (process names), sorted.</summary>
        public static List<string> OtherProxyClients()
        {
            var hits = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    string n = p.ProcessName.ToLowerInvariant();
                    if (!IsOurs(n) && OtherTokens.Any(t => n.Contains(t))) hits.Add(p.ProcessName);
                }
                catch { }
                finally { p.Dispose(); }
            }
            return hits.ToList();
        }

        /// <summary>
        /// The system proxy of this user when it points somewhere other than Clash Verge's
        /// port (left by another client: browsers then go to a proxy that is not there); else null.
        /// </summary>
        public static string ForeignSystemProxy()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(InternetSettings))
                {
                    if (k == null) return null;
                    object en = k.GetValue("ProxyEnable");
                    string server = k.GetValue("ProxyServer") as string ?? "";
                    string pac = k.GetValue("AutoConfigURL") as string ?? "";
                    if (en is int && (int)en != 0 && server.Length > 0 && !server.Contains(":7897")) return server;
                    if (pac.Length > 0 && !pac.Contains(":7897")) return pac;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 「关掉它们」: ends the other proxy clients and clears a system proxy they left (the same
        /// as deploy.ps1 does later). Returns the ones still running (started as administrator,
        /// so only their own 退出 can end them).
        /// </summary>
        public static List<string> StopOtherProxyClients()
        {
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    string n = p.ProcessName.ToLowerInvariant();
                    if (IsOurs(n) || !OtherTokens.Any(t => n.Contains(t))) continue;
                    App.Log("wizard: stopping " + p.ProcessName);
                    p.Kill();
                    p.WaitForExit(3000);
                }
                catch (Exception e) { App.Log("wizard: stop " + p.ProcessName + ": " + e.Message); }
                finally { p.Dispose(); }
            }
            if (ForeignSystemProxy() != null)
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(InternetSettings, true))
                    {
                        k.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                        k.SetValue("ProxyServer", "");
                        k.SetValue("AutoConfigURL", "");
                    }
                    // Tell WinINet (browsers) the settings changed.
                    InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0);
                    InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0);
                    App.Log("wizard: system proxy cleared");
                }
                catch (Exception e) { App.Log("wizard: clear system proxy: " + e.Message); }
            }
            return OtherProxyClients();
        }

        /// <summary>
        /// Ends the given processes (and their children) with taskkill as administrator: one UAC
        /// prompt. False when the prompt was declined or taskkill could not run.
        /// </summary>
        public static bool KillElevated(IEnumerable<string> names)
        {
            var args = new StringBuilder("/F /T");
            foreach (string n in names) args.Append(" /IM \"").Append(n).Append(".exe\"");
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), args.ToString())
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                };
                App.Log("wizard: taskkill (elevated) " + args);
                using (Process p = Process.Start(psi))
                {
                    if (p != null && !p.WaitForExit(15000)) return false;
                }
                System.Threading.Thread.Sleep(500);
                return true;
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                App.Log("wizard: taskkill (elevated): " + e.Message);
                return false;
            }
        }

        [System.Runtime.InteropServices.DllImport("wininet.dll", SetLastError = true)]
        static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);
    }
}
