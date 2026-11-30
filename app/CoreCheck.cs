using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;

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
            if (core == null) throw new InvalidOperationException("没找到 verge-mihomo.exe");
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
                    throw new System.TimeoutException("内核校验超时");
                }
                output += err.Result;
                if (output.Contains("test is successful")) return null;
                Match m = Regex.Matches(output, "level=(?:error|fatal) msg=\"([^\"]*)\"").Cast<Match>().LastOrDefault();
                string msg = m != null ? m.Groups[1].Value : output.Trim().Split('\n').LastOrDefault() ?? "未知错误";
                // Shown only in the wizard on this machine; never logged.
                return msg.Length > 300 ? msg.Substring(0, 300) + "…" : msg;
            }
        }

        public sealed class Readiness
        {
            public bool Service, Tun, Port, Rules, Egress;
            public string EgressDetail = "";
            public bool All { get { return Service && Tun && Port && Rules && Egress; } }
        }

        /// <summary>Same checks as AI_DEPLOY.md step 5 (what deploy.ps1's preflight needs).</summary>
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
                string dir = Path.Combine(Paths.VergeDataDir, "ruleset");
                r.Rules = Directory.Exists(dir) &&
                          Directory.GetFiles(dir, "loyalsoldier-*.yaml").Count(f => new FileInfo(f).Length > 100) >= 2;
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
                    r.EgressDetail = e.Status == WebExceptionStatus.Timeout ? "超时" : e.Status.ToString();
                }
                catch (Exception e) { r.EgressDetail = e.GetType().Name; }
            }
            return r;
        }
    }
}
