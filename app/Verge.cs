using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace ClashGuard
{
    /// <summary>
    /// Restarting the Clash Verge GUI (so it regenerates its runtime config from the
    /// edited profile and reloads the core), and the core's API over its named pipe.
    /// The kill switch stays on throughout: while the GUI is down the core keeps
    /// running, and anything outside the TUN is blocked by the firewall anyway.
    /// </summary>
    static class Verge
    {
        public static string RuntimePath { get { return Path.Combine(Paths.VergeDataDir, "clash-verge.yaml"); } }

        /// <summary>Kills clash-verge.exe and starts it again. Returns an error message, or null.</summary>
        public static string Restart()
        {
            string exe = Paths.FindClashVergeExe();
            if (exe == null) return "没找到 Clash Verge";
            foreach (Process p in Process.GetProcessesByName("clash-verge"))
            {
                try { p.Kill(); p.WaitForExit(8000); }
                catch (Exception e) { App.Log("kill clash-verge: " + e.Message); }
                finally { p.Dispose(); }
            }
            Thread.Sleep(1500);
            Process[] left = Process.GetProcessesByName("clash-verge");
            bool stuck = left.Length > 0;
            foreach (Process p in left) p.Dispose();
            if (stuck)
                return "Clash Verge 关不掉（可能是以管理员身份运行的）。请右键它的托盘图标选「退出」，再从开始菜单打开它，新配置就会生效。";
            try
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
            }
            catch (Exception e) { return "Clash Verge 没能重新打开：" + e.Message + "。请从开始菜单打开它，新配置就会生效。"; }
            return null;
        }

        /// <summary>
        /// True once Clash Verge has rewritten its runtime config after <paramref name="since"/>
        /// and the result contains every needle (node names, residential addresses).
        /// </summary>
        public static bool RuntimeHas(DateTime since, IEnumerable<string> needles)
        {
            try
            {
                if (File.GetLastWriteTime(RuntimePath) < since.AddSeconds(-2)) return false;
                string t = File.ReadAllText(RuntimePath, Encoding.UTF8);
                return needles.All(n => t.Contains(n));
            }
            catch { return false; }
        }

        // ------------------------------------------------------------ core API

        static bool Endpoint(out string pipe, out string secret)
        {
            pipe = ""; secret = "";
            string t = "";
            try { t = File.ReadAllText(RuntimePath, Encoding.UTF8); } catch { }
            secret = Regex.Match(t, @"(?m)^secret:\s*[""']?([^""'\r\n]*?)[""']?\s*$").Groups[1].Value.Trim();
            // The service-run core listens on verge-mihomo-production-<hash>, which is not
            // the name in the runtime config, so look at the live pipes first (as acceptance.ps1 does).
            try
            {
                pipe = Directory.GetFiles(@"\\.\pipe\").Select(Path.GetFileName)
                    .FirstOrDefault(n => n.StartsWith("verge-mihomo", StringComparison.OrdinalIgnoreCase)) ?? "";
            }
            catch { }
            if (pipe.Length == 0)
                pipe = Regex.Match(t, @"(?m)^external-controller-pipe:\s*[""']?\\\\\.\\pipe\\([^""'\r\n]+?)[""']?\s*$").Groups[1].Value.Trim();
            return pipe.Length > 0;
        }

        /// <summary>GET on the core API. Returns the parsed JSON body, or null (status in <paramref name="status"/>).</summary>
        static Dictionary<string, object> Get(string path, int timeoutMs, out int status)
        {
            status = 0;
            string pipe, secret;
            if (!Endpoint(out pipe, out secret)) return null;
            try
            {
                using (var c = new NamedPipeClientStream(".", pipe, PipeDirection.InOut))
                {
                    c.Connect(3000);
                    // HTTP/1.0: no chunked encoding, server closes when done.
                    string req = "GET " + path + " HTTP/1.0\r\nHost: localhost\r\n" +
                                 (secret.Length > 0 ? "Authorization: Bearer " + secret + "\r\n" : "") + "\r\n";
                    byte[] b = Encoding.UTF8.GetBytes(req);
                    c.Write(b, 0, b.Length);
                    c.Flush();
                    var ms = new MemoryStream();
                    if (!c.CopyToAsync(ms).Wait(timeoutMs)) return null;
                    string resp = Encoding.UTF8.GetString(ms.ToArray());
                    Match m = Regex.Match(resp, @"^HTTP/\d\.\d (\d{3})");
                    if (m.Success) status = int.Parse(m.Groups[1].Value);
                    int body = resp.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (body < 0) return null;
                    return new JavaScriptSerializer().DeserializeObject(resp.Substring(body + 4)) as Dictionary<string, object>;
                }
            }
            catch (Exception e)
            {
                App.Log("core api " + Regex.Replace(path, @"\?.*$", "") + ": " + e.GetType().Name);
                return null;
            }
        }

        /// <summary>Members of a proxy group as the running core sees them, or null when the API is unreachable.</summary>
        public static List<string> GroupMembers(string group)
        {
            int status;
            Dictionary<string, object> j = Get("/proxies/" + Uri.EscapeDataString(group), 5000, out status);
            object all;
            if (j == null || !j.TryGetValue("all", out all) || !(all is object[])) return null;
            return ((object[])all).Select(o => Convert.ToString(o)).ToList();
        }

        /// <summary>Latency through one node in ms, or null with the reason in <paramref name="error"/>.</summary>
        public static int? Delay(string proxy, out string error)
        {
            error = null;
            int status;
            Dictionary<string, object> j = Get("/proxies/" + Uri.EscapeDataString(proxy) +
                "/delay?timeout=8000&url=" + Uri.EscapeDataString("https://www.gstatic.com/generate_204"), 15000, out status);
            object d;
            if (j != null && j.TryGetValue("delay", out d))
            {
                int ms = Convert.ToInt32(d);
                if (ms > 0) return ms;
            }
            object msg;
            error = j == null ? (status == 0 ? "测不了（连不上 Clash 内核）" : "HTTP " + status)
                  : j.TryGetValue("message", out msg) ? Convert.ToString(msg) : "超时";
            return null;
        }
    }
}
