using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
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

        /// <summary>
        /// Kills clash-verge.exe and starts it again. <paramref name="whileStopped"/> runs
        /// in between (for edits to Clash Verge's own files, which it would otherwise
        /// overwrite from memory). Returns an error message, or null.
        /// <para>
        /// When Clash Verge starts, its service replaces the running core. If the old core does
        /// not exit, the service refuses to start a second one and Clash Verge stays without a
        /// core (seen with 2.5.10: "process verge-mihomo.exe (PID n) is still running; refusing
        /// a second core", and the 「需要更新系统服务」 dialog) until that process is gone, which
        /// took a reboot. So after the start this watches Clash Verge's log; on that error it
        /// ends the old core (it runs as SYSTEM: Windows asks for admin rights once) and starts
        /// Clash Verge again. <paramref name="progress"/> gets a line to show meanwhile.
        /// </para>
        /// </summary>
        public static string Restart(Action whileStopped = null, Action<string> progress = null)
        {
            string exe = Paths.FindClashVergeExe();
            if (exe == null) return L.T("没找到 Clash Verge", "Clash Verge not found");
            List<int> before = CorePids();
            DateTime started = DateTime.Now;
            string err = StopAndStart(exe, whileStopped);
            if (err != null) return err;
            int stuck = WaitForCore(started, before);
            if (stuck == 0) return null;

            if (stuck > 0)
            {
                App.Log("verge: old core pid " + stuck + " still running, Clash Verge cannot start a new one; ending it");
                if (progress != null) progress(L.T("旧的 Clash 内核卡住了，新内核起不来。正在结束旧内核（Windows 会弹出管理员授权，请点「是」）…", "The old Clash core is stuck and the new one cannot start. Ending the old core (Windows asks for administrator approval: click Yes)…"));
                err = EndCore(stuck);
                if (err != null) return err;
            }
            else App.Log("verge: the core did not start, and what blocked it is gone; starting Clash Verge again");
            if (progress != null) progress(L.T("正在重新打开 Clash Verge…", "Opening Clash Verge again…"));
            started = DateTime.Now;
            err = StopAndStart(exe, null);
            if (err != null) return err;
            stuck = WaitForCore(started, before);
            if (stuck == 0) return null;
            App.Log("verge: the core still does not start after the retry (pid " + stuck + ")");
            return StuckText(stuck, L.T("结束后新内核还是起不来", "the new core still cannot start after ending it"));
        }

        /// <summary>The Clash cores running now (verge-mihomo, verge-mihomo-alpha), any user.</summary>
        static List<int> CorePids()
        {
            var ids = new List<int>();
            foreach (Process p in Process.GetProcesses())
            {
                try { if (p.ProcessName.StartsWith("verge-mihomo", StringComparison.OrdinalIgnoreCase)) ids.Add(p.Id); }
                catch { }
                finally { p.Dispose(); }
            }
            return ids;
        }

        static bool IsCore(int pid)
        {
            try
            {
                // Listed means running; a SYSTEM process cannot be asked HasExited without admin rights.
                using (Process p = Process.GetProcessById(pid))
                    return p.ProcessName.StartsWith("verge-mihomo", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// Watches Clash Verge's log after a start. 0: the core is up, or the log said nothing
        /// either way (the caller's own wait decides then). Otherwise the start failed for good:
        /// the id of the old core that blocks it and still runs, or -1 when none is left.
        /// </summary>
        static int WaitForCore(DateTime since, List<int> before)
        {
            var sw = Stopwatch.StartNew();
            long failedAt = -1;
            int blocker = 0;
            while (sw.ElapsedMilliseconds < 20000)
            {
                Thread.Sleep(500);
                int pid;
                int s = CoreStartState(since, out pid);
                if (s == 1) return 0;
                // A core that was not there before: it started (whatever the log of this version says).
                if (s == 0 && CorePids().Any(id => !before.Contains(id))) return 0;
                if (s == 0) continue;
                if (pid > 0) blocker = pid;
                if (failedAt < 0) failedAt = sw.ElapsedMilliseconds;
                // Clash Verge retries a few times within about two seconds, then gives up.
                if (s == 3 || sw.ElapsedMilliseconds - failedAt > 8000) break;
            }
            if (failedAt < 0) return 0;
            if (blocker > 0 && IsCore(blocker)) return blocker;
            foreach (int id in before) if (IsCore(id)) return id; // the log did not name it
            return -1;
        }

        /// <summary>
        /// What Clash Verge's log (latest.log, one per start) says about starting the core since
        /// <paramref name="since"/>: 0 nothing yet, 1 started, 2 a start failed, 3 it gave up.
        /// <paramref name="pid"/>: the process a failure names, if any.
        /// </summary>
        static int CoreStartState(DateTime since, out int pid)
        {
            pid = 0;
            string text;
            try { text = ReadLog(Path.Combine(Paths.VergeDataDir, "logs", "latest.log")); }
            catch { return 0; }
            return CoreLogState(text, since, out pid);
        }

        /// <summary>A log Clash Verge is still writing (it keeps the file open).</summary>
        public static string ReadLog(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs, Encoding.UTF8)) return r.ReadToEnd();
        }

        /// <summary>The same for the log's text (tested with --core-log).</summary>
        public static int CoreLogState(string text, DateTime since, out int pid)
        {
            pid = 0;
            DateTime from = since.AddTicks(-(since.Ticks % TimeSpan.TicksPerSecond)); // the log has whole seconds here
            int state = 0;
            foreach (string line in text.Split('\n'))
            {
                Match t = Regex.Match(line, @"^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)");
                DateTime when;
                if (!t.Success || !DateTime.TryParseExact(t.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out when) || when < from) continue;
                if (Regex.IsMatch(line, @"服务成功启动核心|running mode changed: \w+ -> (Service|Sidecar)", RegexOptions.IgnoreCase))
                {
                    state = 1;
                    pid = 0;
                    continue;
                }
                Match m = Regex.Match(line, @"\(PID (\d+)\) is still running|refusing a second core", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    if (m.Groups[1].Success) pid = int.Parse(m.Groups[1].Value);
                    if (state != 3) state = 2;
                }
                if (Regex.IsMatch(line, @"core manager initialization failed|Service is Unavailable", RegexOptions.IgnoreCase) && state != 1) state = 3;
            }
            return state;
        }

        /// <summary>
        /// Ends a stuck core. The service's core runs as SYSTEM, so this asks Windows for admin
        /// rights (one UAC prompt, for taskkill). Returns an error message, or null once it is gone.
        /// </summary>
        static string EndCore(int pid)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    p.Kill(); // a core Clash Verge started itself (no service) runs as this user
                    if (p.WaitForExit(10000)) return null;
                }
            }
            catch (ArgumentException) { return null; }         // gone already
            catch (InvalidOperationException) { return null; } // exited meanwhile
            catch (Win32Exception) { }                          // access denied: the service's core
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/F /PID " + pid)
                {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                };
                using (Process k = Process.Start(psi)) if (k != null) k.WaitForExit(20000);
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) // ERROR_CANCELLED: 否 in the UAC prompt
            {
                App.Log("verge: ending core " + pid + ": admin rights declined");
                return StuckText(pid, L.T("要管理员权限才能结束它，刚才的授权没有通过", "ending it needs administrator rights, and that approval was not given"));
            }
            catch (Exception e) { App.Log("verge: taskkill " + pid + ": " + e.Message); }
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 10000)
            {
                if (!IsCore(pid)) { App.Log("verge: old core " + pid + " ended"); return null; }
                Thread.Sleep(300);
            }
            return StuckText(pid, L.T("结束不掉", "it cannot be ended"));
        }

        static string StuckText(int pid, string what)
        {
            return L.T("旧的 Clash 内核（verge-mihomo.exe", "The old Clash core (verge-mihomo.exe") + (pid > 0 ? L.T("，进程 ", ", process ") + pid : "") + L.T("）卡住了，", ") is stuck: ") + what + L.T("。", ". ") +
                   L.T("断网保护一直开着，不会漏出真实 IP。\n可以打开任务管理器 →「详细信息」，右键 verge-mihomo.exe →「结束任务」，", "Protection stays on, so your real IP does not leak.\nOpen Task Manager → Details, right-click verge-mihomo.exe → End task, ") +
                   L.T("再从开始菜单打开 Clash Verge；还不行就重启电脑。", "then open Clash Verge from the Start menu. If that does not help, restart the PC.");
        }

        static string StopAndStart(string exe, Action whileStopped)
        {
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
                return L.T("Clash Verge 关不掉（可能是以管理员身份运行的）。请右键它的托盘图标选「退出」，再从开始菜单打开它，新配置就会生效。", "Clash Verge cannot be closed (it may be running as administrator). Right-click its tray icon, choose Quit, then open it from the Start menu, and the new profile takes effect.");
            if (whileStopped != null)
            {
                try { whileStopped(); }
                catch (Exception e) { App.Log("while clash-verge stopped: " + e.Message); }
            }
            try
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
            }
            catch (Exception e) { return L.T("Clash Verge 没能重新打开：", "Clash Verge did not open again: ") + e.Message + L.T("。请从开始菜单打开它，新配置就会生效。", ". Open it from the Start menu, and the new profile takes effect."); }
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

        /// <summary>One request to the core API. Returns the response body ("" when empty), or null (status in <paramref name="status"/>).</summary>
        static string Call(string method, string path, string json, int timeoutMs, out int status)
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
                    byte[] content = json == null ? new byte[0] : Encoding.UTF8.GetBytes(json);
                    string req = method + " " + path + " HTTP/1.0\r\nHost: localhost\r\n" +
                                 (secret.Length > 0 ? "Authorization: Bearer " + secret + "\r\n" : "") +
                                 (json != null ? "Content-Type: application/json\r\nContent-Length: " + content.Length + "\r\n" : "") + "\r\n";
                    byte[] b = Encoding.UTF8.GetBytes(req);
                    c.Write(b, 0, b.Length);
                    if (content.Length > 0) c.Write(content, 0, content.Length);
                    c.Flush();
                    var ms = new MemoryStream();
                    if (!c.CopyToAsync(ms).Wait(timeoutMs)) return null;
                    string resp = Encoding.UTF8.GetString(ms.ToArray());
                    Match m = Regex.Match(resp, @"^HTTP/\d\.\d (\d{3})");
                    if (m.Success) status = int.Parse(m.Groups[1].Value);
                    int body = resp.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    return body < 0 ? null : resp.Substring(body + 4);
                }
            }
            catch (Exception e)
            {
                App.Log("core api " + method + " " + Regex.Replace(path, @"\?.*$", "") + ": " + e.GetType().Name);
                return null;
            }
        }

        /// <summary>GET on the core API. Returns the parsed JSON body, or null (status in <paramref name="status"/>).</summary>
        static Dictionary<string, object> Get(string path, int timeoutMs, out int status)
        {
            string body = Call("GET", path, null, timeoutMs, out status);
            if (string.IsNullOrEmpty(body)) return null;
            try { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(body) as Dictionary<string, object>; }
            catch (Exception e)
            {
                App.Log("core api GET " + Regex.Replace(path, @"\?.*$", "") + ": " + e.GetType().Name);
                return null;
            }
        }

        /// <summary>
        /// The member a select group is using in the running core, or null when the API
        /// is unreachable. <paramref name="all"/> gets the group's members.
        /// </summary>
        public static string GroupNow(string group, out List<string> all)
        {
            all = null;
            int status;
            Dictionary<string, object> j = Get("/proxies/" + Uri.EscapeDataString(group), 5000, out status);
            object a, now;
            if (j == null || !j.TryGetValue("all", out a) || !(a is object[])) return null;
            all = ((object[])a).Select(o => Convert.ToString(o)).ToList();
            return j.TryGetValue("now", out now) ? Convert.ToString(now) : null;
        }

        /// <summary>
        /// Selects a member of a select group in the running core (as clicking it in
        /// Clash Verge does; the core remembers it across restarts). Returns an error, or null.
        /// </summary>
        public static string Select(string group, string member)
        {
            int status;
            string json = new JavaScriptSerializer().Serialize(new Dictionary<string, string> { { "name", member } });
            string body = Call("PUT", "/proxies/" + Uri.EscapeDataString(group), json, 8000, out status);
            if (status == 204 || status == 200) return null;
            if (body == null && status == 0) return L.T("无法连接 Clash 内核", "Cannot reach the Clash core");
            return L.T("Clash 内核拒绝了（HTTP ", "The Clash core refused (HTTP ") + status + (string.IsNullOrEmpty(body) ? "" : L.T("：", ": ") + body.Trim()) + L.T("）", ")");
        }

        /// <summary>A rule provider as the running core reports it.</summary>
        public sealed class RuleProvider
        {
            public string Name = "", Vehicle = "", UpdatedAt = "";
            public int Rules;
        }

        /// <summary>The core's rule providers (GET /providers/rules), or null when the API is unreachable.</summary>
        public static List<RuleProvider> RuleProviders()
        {
            int status;
            Dictionary<string, object> j = Get("/providers/rules", 5000, out status);
            object p;
            if (j == null || !j.TryGetValue("providers", out p) || !(p is Dictionary<string, object>)) return null;
            var list = new List<RuleProvider>();
            foreach (KeyValuePair<string, object> kv in (Dictionary<string, object>)p)
            {
                var d = kv.Value as Dictionary<string, object>;
                if (d == null) continue;
                object v;
                var r = new RuleProvider { Name = kv.Key };
                if (d.TryGetValue("vehicleType", out v)) r.Vehicle = Convert.ToString(v);
                if (d.TryGetValue("updatedAt", out v)) r.UpdatedAt = Convert.ToString(v);
                if (d.TryGetValue("ruleCount", out v)) { try { r.Rules = Convert.ToInt32(v); } catch { } }
                list.Add(r);
            }
            return list;
        }

        /// <summary>
        /// Has the core download its empty HTTP rule providers again (PUT /providers/rules/&lt;name&gt;,
        /// what 更新 on Clash Verge's 规则 page does). Mihomo does not retry a first download that
        /// failed (say, while TUN was still coming up): the provider stays empty for its whole
        /// interval, a day here. Returns null when all of them loaded, else what went wrong.
        /// </summary>
        public static string RefetchEmptyRuleProviders()
        {
            List<RuleProvider> all = RuleProviders();
            if (all == null) return L.T("无法连接 Clash 内核", "Cannot reach the Clash core");
            var errors = new List<string>();
            foreach (RuleProvider r in all.Where(x => x.Rules == 0 && string.Equals(x.Vehicle, "HTTP", StringComparison.OrdinalIgnoreCase)))
            {
                int status;
                string body = Call("PUT", "/providers/rules/" + Uri.EscapeDataString(r.Name), null, 60000, out status);
                App.Log("rule provider " + r.Name + " refetch: HTTP " + status + (string.IsNullOrEmpty(body) ? "" : " " + body.Trim()));
                if (status == 204 || status == 200) continue;
                string why = status == 0 ? L.T("内核没有回应", "the core did not answer") : "HTTP " + status;
                try
                {
                    var j = new JavaScriptSerializer().DeserializeObject(body ?? "") as Dictionary<string, object>;
                    object m;
                    // "Get \"https://cdn.jsdelivr.net/...\": net/http: TLS handshake timeout": the URL is in the profile already.
                    if (j != null && j.TryGetValue("message", out m)) why = Regex.Replace(Convert.ToString(m), @"^Get ""[^""]*"":\s*", "");
                }
                catch { }
                errors.Add(r.Name + L.T("：", ": ") + why);
            }
            return errors.Count == 0 ? null : string.Join("; ", errors);
        }

        /// <summary>
        /// Closes the open connections that go through <paramref name="proxy"/>, so they
        /// reconnect through the newly selected one instead of keeping the old IP.
        /// Returns how many were closed, or -1 when the API is unreachable.
        /// </summary>
        public static int CloseConnectionsVia(string proxy) { return CloseConnectionsVia(new[] { proxy }); }

        /// <summary>Closes the open connections whose chain has any of <paramref name="proxies"/>; -1 when the API is unreachable.</summary>
        public static int CloseConnectionsVia(ICollection<string> proxies)
        {
            int status;
            Dictionary<string, object> j = Get("/connections", 8000, out status);
            object conns;
            if (j == null || !j.TryGetValue("connections", out conns)) return -1;
            int n = 0;
            foreach (object o in (conns as object[]) ?? new object[0])
            {
                var c = o as Dictionary<string, object>;
                object chains, id;
                if (c == null || !c.TryGetValue("chains", out chains) || !c.TryGetValue("id", out id)) continue;
                if (!((chains as object[]) ?? new object[0]).Any(x => proxies.Contains(Convert.ToString(x)))) continue;
                Call("DELETE", "/connections/" + Uri.EscapeDataString(Convert.ToString(id)), null, 3000, out status);
                n++;
            }
            return n;
        }

        // ------------------------------------------------------------ profiles.yaml "selected"

        // Clash Verge records the node picked in its 代理 page per group in the current
        // profile item (profiles.yaml: "selected: - name: <group> now: <node>") and selects
        // it again whenever it starts. A choice made through the core API alone would be
        // undone by that, so after switching, the stale record is dropped (Clash Verge
        // stopped) and the core's own memory of the selection is what remains.

        static string ProfilesYaml { get { return Path.Combine(Paths.VergeDataDir, "profiles.yaml"); } }

        /// <summary>
        /// The node Clash Verge recorded for <paramref name="group"/> in the current profile,
        /// or null when there is none. <paramref name="unknown"/> is set when the file has a
        /// layout this does not read (then the record may exist).
        /// </summary>
        public static string RecordedSelection(string group, out bool unknown, string path = null)
        {
            unknown = false;
            List<string> lines;
            try { lines = ReadLines(path ?? ProfilesYaml); }
            catch { return null; }
            int key, count;
            string now;
            List<int> entry = SelectedEntry(lines, group, out key, out count, out now, out unknown);
            return entry != null ? now ?? "" : null;
        }

        /// <summary>
        /// Removes Clash Verge's record for <paramref name="group"/> from the current profile item.
        /// Only call while clash-verge.exe is not running. Keeps a backup next to ClashGuard's data.
        /// Returns true when a record was removed.
        /// </summary>
        public static bool ForgetRecordedSelection(string group, string path = null)
        {
            bool test = path != null;
            path = path ?? ProfilesYaml;
            byte[] bytes = File.ReadAllBytes(path);
            bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            string text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            string nl = text.Contains("\r\n") ? "\r\n" : "\n";
            List<string> lines = text.Replace("\r\n", "\n").Split('\n').ToList();
            int key, count;
            string now;
            bool unknown;
            List<int> entry = SelectedEntry(lines, group, out key, out count, out now, out unknown);
            if (entry == null) return false;
            var drop = new List<int>(entry);
            if (count == 1) drop.Add(key); // the list would be empty: drop "selected:" too (the field is optional)
            foreach (int i in drop.Distinct().OrderByDescending(x => x)) lines.RemoveAt(i);

            string backup = test ? path + ".bak"
                : Path.Combine(Paths.DataDir, "profiles.yaml.bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            File.Copy(path, backup, true);
            byte[] body = new UTF8Encoding(false).GetBytes(string.Join(nl, lines));
            File.WriteAllBytes(path, bom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray() : body);
            bool again;
            List<string> check = ReadLines(path);
            if (SelectedEntry(check, group, out key, out count, out now, out again) != null || again)
            {
                File.Copy(backup, path, true);
                throw new InvalidOperationException(L.T("profiles.yaml 改完对不上，已恢复原样", "profiles.yaml did not read back as written, so it was put back as it was"));
            }
            if (!test) App.Log("profiles.yaml: dropped a group's recorded selection (backup " + Path.GetFileName(backup) + ")");
            return true;
        }

        static List<string> ReadLines(string path)
        {
            return File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n").Split('\n').ToList();
        }

        static int IndentOf(string l)
        {
            int i = 0;
            while (i < l.Length && l[i] == ' ') i++;
            return i;
        }

        static bool Blank(string l)
        {
            string t = l.Trim();
            return t.Length == 0 || t.StartsWith("#", StringComparison.Ordinal);
        }

        /// <summary>
        /// The lines of the "selected" entry for <paramref name="group"/> in the current
        /// profile item, or null. <paramref name="key"/> is the "selected:" line and
        /// <paramref name="count"/> the number of entries under it.
        /// </summary>
        static List<int> SelectedEntry(List<string> lines, string group, out int key, out int count, out string now, out bool unknown)
        {
            key = -1; count = 0; now = null; unknown = false;
            string current = null;
            int items = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                Match m = Regex.Match(lines[i], @"^current:\s*(.*)$");
                if (m.Success) current = ProfileEditor.Scalar(m.Groups[1].Value);
                if (Regex.IsMatch(lines[i], @"^items:\s*(#.*)?$")) items = i;
            }
            if (string.IsNullOrEmpty(current) || items < 0) return null;

            // The items, up to the next top-level key.
            int end = lines.Count;
            for (int i = items + 1; i < lines.Count; i++)
                if (lines[i].Length > 0 && lines[i][0] != ' ' && lines[i][0] != '-' && lines[i][0] != '#') { end = i; break; }
            int itemIndent = -1;
            var starts = new List<int>();
            for (int i = items + 1; i < end; i++)
            {
                if (Blank(lines[i])) continue;
                int ind = IndentOf(lines[i]);
                if (itemIndent < 0) itemIndent = ind;
                if (ind == itemIndent && lines[i].Substring(ind).StartsWith("- ", StringComparison.Ordinal)) starts.Add(i);
            }
            int ks = itemIndent + 2;
            for (int s = 0; s < starts.Count; s++)
            {
                int a = starts[s], b = s + 1 < starts.Count ? starts[s + 1] : end;
                string uid = null;
                int sel = -1;
                for (int i = a; i < b; i++)
                {
                    string l = i != a ? lines[i] : lines[i].Length > itemIndent + 2 ? new string(' ', ks) + lines[i].Substring(itemIndent + 2).TrimStart() : "";
                    if (Blank(l) || IndentOf(l) != ks) continue;
                    Match m = Regex.Match(l.Substring(ks), @"^(uid|selected)\s*:\s*(.*)$");
                    if (!m.Success) continue;
                    if (m.Groups[1].Value == "uid") uid = ProfileEditor.Scalar(m.Groups[2].Value);
                    else
                    {
                        sel = i;
                        string inline = ProfileEditor.Scalar(m.Groups[2].Value);
                        if (inline.Length > 0 && inline != "[]") { unknown = true; return null; }
                    }
                }
                if (uid != current) continue;
                if (sel < 0) return null;

                // Entries: "- name: g" / "  now: n", at the key's indent (serde_yaml) or deeper.
                key = sel;
                int entryIndent = -1;
                List<int> cur = null, found = null;
                string curName = null, curNow = null, foundNow = null;
                Action close = () =>
                {
                    if (cur != null && curName == group && found == null) { found = cur; foundNow = curNow; }
                };
                for (int i = sel + 1; i < b; i++)
                {
                    string l = lines[i];
                    if (l.Trim().Length == 0) continue;
                    int ind = IndentOf(l);
                    bool dash = l.Substring(ind).StartsWith("- ", StringComparison.Ordinal) || l.Substring(ind) == "-";
                    if (entryIndent < 0)
                    {
                        if (!dash || ind < ks) break;
                        entryIndent = ind;
                    }
                    if (ind < entryIndent || (ind == entryIndent && !dash)) break;
                    if (ind == entryIndent && dash)
                    {
                        close();
                        cur = new List<int>();
                        curName = curNow = null;
                        count++;
                    }
                    cur.Add(i);
                    string kv = ind == entryIndent ? l.Substring(ind + 1).Trim() : l.Trim();
                    Match m = Regex.Match(kv, @"^(name|now)\s*:\s*(.*)$");
                    if (m.Success)
                    {
                        if (m.Groups[1].Value == "name") curName = ProfileEditor.Scalar(m.Groups[2].Value);
                        else curNow = ProfileEditor.Scalar(m.Groups[2].Value);
                    }
                    else if (kv.StartsWith("{", StringComparison.Ordinal)) { unknown = true; return null; }
                }
                close();
                now = foundNow;
                return found;
            }
            return null;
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
            error = j == null ? (status == 0 ? L.T("无法连接 Clash 内核", "Cannot reach the Clash core") : "HTTP " + status)
                  : j.TryGetValue("message", out msg) ? Convert.ToString(msg) : L.T("超时", "timed out");
            return null;
        }
    }
}
