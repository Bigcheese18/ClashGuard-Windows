using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ClashGuard
{
    /// <summary>One line of the 记录 page's event list.</summary>
    sealed class RecordEvent
    {
        public DateTime Time;
        public Mark Mark;
        public string Text = "";
        /// <summary>The gray line under it, or "".</summary>
        public string Detail = "";
        /// <summary>A script run's log (查看日志), or null.</summary>
        public string LogPath;
        /// <summary>Where it came from, for merging: state:ok, state:off:paused, run:pause, wd:repaired...</summary>
        public string Kind = "";

        public RecordEvent Copy() { return (RecordEvent)MemberwiseClone(); }
    }

    /// <summary>
    /// 记录: what happened on one day, put together from what ClashGuard keeps anyway:
    /// history.log (protection states, starts and exits, sleep, exit IP changes, Clash Verge
    /// updates), the script runs' logs in runs\ (acceptance, turning protection on and off,
    /// pauses...) and the watchdog's log in the guard dir (repairs, the end of a pause, errors).
    /// Nothing is written for it. No IPs: history.log has none, and the page masks the rest
    /// when 隐藏 IP is on.
    /// </summary>
    static class Records
    {
        /// <summary>Previews: these besides the preview history, instead of this machine's run and watchdog logs.</summary>
        public static List<RecordEvent> PreviewExtra;

        /// <summary>The events of <paramref name="day"/>, newest first.</summary>
        public static List<RecordEvent> Day(DateTime day)
        {
            DateTime from = day.Date, to = from.AddDays(1);
            var list = new List<RecordEvent>();
            try { FromHistory(list, from, to); }
            catch (Exception e) { App.Log("records history: " + e.Message); }
            if (PreviewExtra != null) list.AddRange(PreviewExtra.Where(e => e.Time >= from && e.Time < to));
            else
            {
                try { FromRuns(list, from, to); }
                catch (Exception e) { App.Log("records runs: " + e.Message); }
                try { list.AddRange(WatchdogEvents().Where(e => e.Time >= from && e.Time < to)); }
                catch (Exception e) { App.Log("records watchdog: " + e.Message); }
            }
            Merge(list);
            // newest first; at one second, the order they were added in
            return list.Select((e, i) => new { e, i }).OrderByDescending(x => x.e.Time).ThenByDescending(x => x.i).Select(x => x.e).ToList();
        }

        /// <summary>
        /// One line for one thing: a state change that a script run caused goes into the run's line
        /// (暂停 and 已暂停, 关闭 and 已关闭, 开启 / 立即恢复 and 保护正常), the end of a pause the watchdog
        /// logged stands for the state change, and the watchdog putting filters back right after a run
        /// that changes them (开启, 恢复, 直连程序) is that run's doing, not a repair.
        /// </summary>
        static void Merge(List<RecordEvent> list)
        {
            List<RecordEvent> runs = list.Where(e => e.Kind.StartsWith("run:", StringComparison.Ordinal)).ToList();
            List<RecordEvent> backs = list.Where(e => e.Kind == "wd:back").ToList();
            // the newest run of these that started at most 5 minutes before t (or a minute after: the check that saw the state may come first)
            Func<DateTime, string[], RecordEvent> runBefore = (t, keys) => runs
                .Where(r => keys.Contains(r.Kind.Substring(4)) && r.Time <= t.AddMinutes(1) && (t - r.Time).TotalMinutes <= 5)
                .OrderByDescending(r => r.Time).FirstOrDefault();
            list.RemoveAll(e =>
            {
                RecordEvent r = null;
                if (e.Kind == "state:off:paused") r = runBefore(e.Time, new[] { "pause" });
                else if (e.Kind == "state:off") r = runBefore(e.Time, new[] { "off", "pause" }); // (before 0.8 a pause was written as plain off)
                else if (e.Kind == "state:ok")
                {
                    r = runBefore(e.Time, new[] { "on", "resume" });
                    if (r == null && backs.Any(b => Math.Abs((e.Time - b.Time).TotalMinutes) <= 3)) return true;
                }
                else if (e.Kind == "wd:repaired") return runBefore(e.Time, new[] { "on", "resume", "direct", "pause", "harden" }) != null;
                if (r == null) return false;
                if (r.Detail.Length == 0) r.Detail = e.Detail;
                return true;
            });
        }

        // ------------------------------------------------------------ history.log

        static void FromHistory(List<RecordEvent> list, DateTime from, DateTime to)
        {
            List<HistoryEvent> all = History.Events();
            string state = null, stateArg = "";   // the last protection state written
            bool broke = false;                   // a start / stop / sleep since then: the state is written again
            string version = null;                // the version of the last start that had one
            for (int i = 0; i < all.Count; i++)
            {
                HistoryEvent e = all[i];
                bool today = e.Time >= from && e.Time < to;
                if (e.Kind == "start")
                {
                    if (today)
                    {
                        bool updated = version != null && e.Arg.Length > 0 && e.Arg != version;
                        list.Add(new RecordEvent
                        {
                            Time = e.Time, Mark = updated ? Mark.Info : Mark.None, Kind = "start",
                            Text = updated ? L.T("ClashGuard 已更新到 " + e.Arg, "ClashGuard updated to " + e.Arg) : L.T("ClashGuard 启动", "ClashGuard started"),
                            Detail = updated ? L.T("从 " + version + " 更新", "From " + version) : e.Arg.Length > 0 ? L.T("版本 ", "Version ") + e.Arg : "",
                        });
                    }
                    if (e.Arg.Length > 0) version = e.Arg;
                    broke = true;
                }
                else if (e.Kind == "stop" || e.Kind == "sleep")
                {
                    if (today)
                        list.Add(new RecordEvent
                        {
                            Time = e.Time, Mark = Mark.None, Kind = e.Kind,
                            Text = e.Kind == "stop" ? L.T("ClashGuard 退出", "ClashGuard quit") : L.T("电脑进入睡眠", "The PC went to sleep"),
                            Detail = e.Kind == "stop" ? L.T("断网保护和自愈任务不受影响，继续运行", "Protection and the watchdog keep running") : "",
                        });
                    broke = true;
                }
                else if (e.Kind == "exit")
                {
                    if (today)
                        list.Add(e.Arg == "switched"
                            ? new RecordEvent { Time = e.Time, Mark = Mark.Info, Text = L.T("在「管理节点」中切换了出口", "The exit was switched in Nodes") }
                            : new RecordEvent
                            {
                                Time = e.Time, Mark = Mark.Info, Text = L.T("海外出口 IP 变了", "The overseas exit IP changed"),
                                Detail = L.T("不是在「管理节点」中切换的：可能是住宅服务商换了 IP，或在 Clash Verge 里选了别的节点", "Not switched in Nodes: the residential provider may have changed the IP, or another node was picked in Clash Verge"),
                            });
                }
                else if (e.Kind == "verge")
                {
                    if (today)
                        list.Add(new RecordEvent
                        {
                            Time = e.Time, Mark = Mark.Info, Text = L.T("Clash Verge 更新到 " + e.Arg, "Clash Verge updated to " + e.Arg),
                            Detail = L.T("开启了自动验收时，保护恢复后会在后台跑一次普通验收", "With automatic acceptance on, the quiet tests run in the background once protection is back"),
                        });
                }
                else if (History.IsState(e.Kind))
                {
                    // A cut or warning under 20 seconds is a check catching up (as 保护记录 counts cuts): as if it had not been.
                    if ((e.Kind == History.Cut || e.Kind == History.Warn) && Lasted(all, i).TotalSeconds < 20) continue;
                    bool same = e.Kind == state && e.Arg == stateArg;
                    if (today && !(broke && same)) list.Add(StateEvent(e, state, stateArg, all, i));
                    state = e.Kind;
                    stateArg = e.Arg;
                    broke = false;
                }
            }
        }

        /// <summary>When the state at <paramref name="i"/> ended (the next state, start, stop or sleep), or null while it lasts.</summary>
        static DateTime? End(List<HistoryEvent> all, int i)
        {
            for (int j = i + 1; j < all.Count; j++)
                if (History.IsState(all[j].Kind) || History.IsBreak(all[j].Kind)) return all[j].Time;
            return null;
        }

        static TimeSpan Lasted(List<HistoryEvent> all, int i)
        {
            DateTime? end = End(all, i);
            return end.HasValue ? end.Value - all[i].Time : TimeSpan.MaxValue;
        }

        static RecordEvent StateEvent(HistoryEvent e, string before, string beforeArg, List<HistoryEvent> all, int i)
        {
            DateTime? end = End(all, i);
            string lasted = end.HasValue ? L.T("持续 ", "Lasted ") + History.Duration(end.Value - e.Time) : L.T("持续到现在", "Still so now");
            var r = new RecordEvent { Time = e.Time, Kind = "state:" + e.Kind + (e.Arg.Length > 0 ? ":" + e.Arg : "") };
            switch (e.Kind)
            {
                case History.Ok:
                    r.Mark = Mark.Ok;
                    r.Text = before == History.Cut ? L.T("代理恢复，保护正常", "The proxy is back, protected")
                           : before == History.Off && beforeArg == "paused" ? L.T("暂停结束，保护恢复正常", "The pause is over, protected")
                           : before == History.Off ? L.T("断网保护已开启", "Protection is on")
                           : before == History.Leak ? L.T("不再泄漏，保护正常", "No longer leaking, protected")
                           : before == History.Warn ? L.T("保护恢复完整", "Protection is complete again")
                           : L.T("保护正常", "Protected");
                    break;
                case History.Cut:
                    r.Mark = Mark.Warn;
                    r.Text = L.T("代理不可用，已断网", "The proxy failed, cut off");
                    r.Detail = L.T("保护生效，没有泄漏 IP · ", "Protection worked, the IP did not leak · ") + lasted;
                    break;
                case History.Leak:
                    r.Mark = Mark.Fail;
                    r.Text = L.T("IP 泄漏：海外网站看到了国内 IP", "IP leak: overseas sites saw the domestic IP");
                    r.Detail = lasted;
                    break;
                case History.Warn:
                    r.Mark = Mark.Warn;
                    r.Text = L.T("保护不完整", "Protection incomplete");
                    r.Detail = L.T("例如过滤规则缺失、自愈任务停止，详情见当时的概览 · ", "Filters missing or the watchdog stopped, for example · ") + lasted;
                    break;
                default: // off
                    r.Mark = Mark.Warn;
                    r.Text = e.Arg == "paused" ? L.T("断网保护已暂停", "Protection paused") : L.T("断网保护已关闭", "Protection is off");
                    r.Detail = L.T("这段时间代理断开时，程序会直接使用真实 IP 联网 · ", "Programs used the real IP whenever the proxy dropped · ") + lasted;
                    break;
            }
            return r;
        }

        // ------------------------------------------------------------ runs\run-<key>-<yyyyMMdd-HHmmss>.log

        static readonly Regex RunName = new Regex(@"^run-(.+)-(\d{8}-\d{6})\.log$");
        static readonly Dictionary<string, KeyValuePair<string, RecordEvent>> RunCache = new Dictionary<string, KeyValuePair<string, RecordEvent>>();

        static void FromRuns(List<RecordEvent> list, DateTime from, DateTime to)
        {
            var dir = new DirectoryInfo(Paths.RunsDir);
            if (!dir.Exists) return;
            foreach (FileInfo f in dir.GetFiles("run-*.log"))
            {
                Match m = RunName.Match(f.Name);
                DateTime t;
                if (!m.Success || !DateTime.TryParseExact(m.Groups[2].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue;
                if (t < from || t >= to) continue;
                string key = f.Length + ":" + f.LastWriteTimeUtc.Ticks;
                KeyValuePair<string, RecordEvent> hit;
                lock (RunCache)
                    if (RunCache.TryGetValue(f.FullName, out hit) && hit.Key == key) { list.Add(hit.Value.Copy()); continue; }
                RecordEvent e = RunEvent(m.Groups[1].Value, t, f);
                lock (RunCache) RunCache[f.FullName] = new KeyValuePair<string, RecordEvent>(key, e);
                list.Add(e.Copy());
            }
        }

        static string RunTitle(string key)
        {
            switch (key)
            {
                case "acceptance": return L.T("普通验收", "Acceptance");
                case "disruptive": return L.T("破坏性验收", "Disruptive acceptance");
                case "on": return L.T("开启断网保护", "Turn protection on");
                case "off": return L.T("关闭断网保护", "Turn protection off");
                case "pause": return L.T("暂停断网保护", "Pause protection");
                case "resume": return L.T("立即恢复断网保护", "Resume protection now");
                case "restore": return L.T("恢复到部署前", "Restore the pre-install state");
                case "install-profile": return L.T("写入 Clash Verge 配置", "Write the Clash Verge profile");
                case "winget-clash-verge": return L.T("安装 Clash Verge Rev", "Install Clash Verge Rev");
                case "harden": return L.T("收紧程序文件夹权限", "Tighten the program folder's permissions");
                case "direct": return L.T("设置直连程序", "Set direct programs");
                default: return key;
            }
        }

        static readonly Regex ExitLine = new Regex(@"__CLASHGUARD_EXIT__\s+(-?\d+)");
        static readonly Regex PauseLine = new Regex(@"pause start: (\d+) min, until \d{4}-\d\d-\d\d (\d\d:\d\d)");
        static readonly Regex FailLine = new Regex(@"(?m)^(?:\d\d:\d\d:\d\d )?(?:FAIL|ERROR)\b[:\s]*(.+?)\s*$");

        static RecordEvent RunEvent(string key, DateTime t, FileInfo f)
        {
            var e = new RecordEvent { Time = t, Text = RunTitle(key), LogPath = f.FullName, Kind = "run:" + key };
            string text = Probe.ReadTail(f.FullName, 256 * 1024) ?? "";
            Match exit = ExitLine.Match(text);
            if (!exit.Success)
            {
                bool running = (DateTime.Now - f.LastWriteTime).TotalMinutes < 15;
                e.Mark = running ? Mark.Wait : Mark.Warn;
                e.Detail = running ? L.T("正在运行", "Running") : L.T("没有运行完（窗口被关闭，或电脑关机）", "Did not finish (the window was closed, or the PC shut down)");
                return e;
            }
            int code;
            int.TryParse(exit.Groups[1].Value, out code);

            Match p = PauseLine.Match(text);
            if (key == "pause" && p.Success)
            {
                int min;
                int.TryParse(p.Groups[1].Value, out min);
                string len = min % 60 == 0 ? L.T(min / 60 + " 小时", min / 60 + " h") : L.T(min + " 分钟", min + " min");
                e.Text = L.T("暂停断网保护 " + len + "，" + p.Groups[2].Value + " 自动恢复", "Paused protection for " + len + ", back at " + p.Groups[2].Value);
            }

            List<TestResult> tests = RunnerForm.ParseTests(text);
            if (key == "acceptance" || key == "on") tests = tests.Where(x => RunnerForm.QuietTests.Contains(x.Number)).ToList();
            int pass = tests.Count(x => x.State == "PASS"), fail = tests.Count(x => x.State == "FAIL");
            if (fail > 0)
            {
                TestResult first = tests.First(x => x.State == "FAIL");
                e.Mark = Mark.Fail;
                e.Detail = L.T("失败 " + fail + " 项，通过 " + pass + " 项 · 第 " + RunnerForm.TestLabel(first.Number) + " 项：", fail + " failed, " + pass + " passed · " + RunnerForm.TestLabel(first.Number) + ". ") +
                           RunnerForm.TestName(first.Number);
            }
            else if (code != 0)
            {
                e.Mark = Mark.Fail;
                Match why = FailLine.Matches(text).Cast<Match>().LastOrDefault();
                string reason = why != null ? why.Groups[1].Value : "";
                if (reason.Length > 160) reason = reason.Substring(0, 160) + "…";
                e.Detail = L.T("失败（退出码 " + code + "）", "Failed (exit code " + code + ")") + (reason.Length > 0 ? L.T("：", ": ") + reason : "");
            }
            else
            {
                e.Mark = Mark.Ok;
                if (pass > 0) e.Detail = L.T("通过 " + pass + " 项", pass + " passed");
            }
            return e;
        }

        // ------------------------------------------------------------ the watchdog's log

        static string _wdKey;
        static List<RecordEvent> _wd;

        public static string WatchdogLog { get { return Path.Combine(Paths.GuardDir, "watchdog.log"); } }

        /// <summary>What the watchdog did besides "all is well": repairs, the end of a pause, errors. Repeats a minute apart are one event.</summary>
        static List<RecordEvent> WatchdogEvents()
        {
            FileInfo[] files = new[] { WatchdogLog + ".old", WatchdogLog }.Where(File.Exists).Select(x => new FileInfo(x)).ToArray();
            string key = string.Join("|", files.Select(x => x.Name + ":" + x.Length + ":" + x.LastWriteTimeUtc.Ticks));
            lock (RunCache) if (key == _wdKey && _wd != null) return _wd;
            var events = new List<RecordEvent>();
            RecordEvent last = null;
            string lastMsg = null, lastBase = "";
            DateTime lastAt = DateTime.MinValue;
            int count = 0;
            foreach (FileInfo f in files)
                using (var r = new StreamReader(new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8))
                {
                    string line;
                    while ((line = r.ReadLine()) != null)
                    {
                        if (line.Length < 21) continue;
                        string msg = line.Substring(20);
                        bool repaired = msg.StartsWith("WFP filters repaired", StringComparison.Ordinal),
                             back = msg.StartsWith("WFP filters back after the pause", StringComparison.Ordinal),
                             task = msg.StartsWith("task registered/repaired: ", StringComparison.Ordinal),
                             failed = msg.StartsWith("FAIL: ", StringComparison.Ordinal);
                        if (!repaired && !back && !task && !failed) continue;
                        DateTime t;
                        if (!DateTime.TryParseExact(line.Substring(0, 19), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue;
                        // the same message every minute (a fault that stays): one event, with how long
                        string same = repaired ? "repaired" : msg;
                        if (last != null && same == lastMsg && (t - lastAt).TotalMinutes <= 3)
                        {
                            count++;
                            lastAt = t;
                            last.Detail = (lastBase.Length > 0 ? lastBase + "\n" : "") +
                                          L.T("每分钟一次，共 " + count + " 次，到 " + t.ToString("HH:mm"), "Every minute, " + count + " times, until " + t.ToString("HH:mm"));
                            continue;
                        }
                        last = new RecordEvent { Time = t, Kind = repaired ? "wd:repaired" : back ? "wd:back" : task ? "wd:task" : "wd:fail" };
                        if (repaired)
                        {
                            last.Mark = Mark.Warn;
                            last.Text = L.T("自愈任务补回了断网保护的过滤规则", "The watchdog put the protection filters back");
                            last.Detail = L.T("发现过滤规则缺失或不完整", "It found them missing or incomplete");
                        }
                        else if (back)
                        {
                            last.Mark = Mark.Ok;
                            last.Text = L.T("暂停结束，自愈任务恢复了断网保护", "The pause ended; the watchdog turned protection back on");
                        }
                        else if (task)
                        {
                            last.Mark = Mark.Info;
                            last.Text = L.T("自愈任务重新注册了计划任务 ", "The watchdog registered its scheduled task again: ") + msg.Substring(26).Trim();
                        }
                        else
                        {
                            last.Mark = Mark.Fail;
                            last.Text = L.T("自愈任务出错", "The watchdog failed");
                            last.Detail = msg.Substring(6).Trim();
                        }
                        events.Add(last);
                        lastBase = last.Detail;
                        lastMsg = same;
                        lastAt = t;
                        count = 1;
                    }
                }
            lock (RunCache)
            {
                _wdKey = key;
                _wd = events;
            }
            return events;
        }
    }
}
