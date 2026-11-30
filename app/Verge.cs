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

        /// <summary>
        /// Kills clash-verge.exe and starts it again. <paramref name="whileStopped"/> runs
        /// in between (for edits to Clash Verge's own files, which it would otherwise
        /// overwrite from memory). Returns an error message, or null.
        /// </summary>
        public static string Restart(Action whileStopped = null)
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
            if (whileStopped != null)
            {
                try { whileStopped(); }
                catch (Exception e) { App.Log("while clash-verge stopped: " + e.Message); }
            }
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
            if (body == null && status == 0) return "连不上 Clash 内核";
            return "Clash 内核拒绝了（HTTP " + status + (string.IsNullOrEmpty(body) ? "" : "：" + body.Trim()) + "）";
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
                throw new InvalidOperationException("profiles.yaml 改完对不上，已恢复原样");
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
            error = j == null ? (status == 0 ? "测不了（连不上 Clash 内核）" : "HTTP " + status)
                  : j.TryGetValue("message", out msg) ? Convert.ToString(msg) : "超时";
            return null;
        }
    }
}
