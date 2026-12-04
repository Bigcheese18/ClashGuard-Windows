using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace ClashGuard
{
    /// <summary>One line of the protection history.</summary>
    sealed class HistoryEvent
    {
        public DateTime Time;
        /// <summary>A state (ok, cut, leak, warn, off), or start, stop, sleep, exit, verge.</summary>
        public string Kind = "";
        /// <summary>exit: "switched" when it was 管理节点; start: the ClashGuard version; verge: the new Clash Verge version; off: "paused" for 暂停保护.</summary>
        public string Arg = "";
    }

    /// <summary>A stretch of the timeline in one state ("gap": ClashGuard not running, or the PC asleep).</summary>
    sealed class HistorySpan
    {
        public DateTime From, To;
        public string Kind = "";
        public TimeSpan Length { get { return To - From; } }
    }

    /// <summary>
    /// What the protection did over the last days, for 保护记录 on the 记录 page: a line in
    /// history.log (data folder) each time the state changes, when an exit IP changes, and when
    /// ClashGuard starts, exits or the PC sleeps, and when Clash Verge is updated. Kept 31 days (30 are shown). No IPs and
    /// no node names: the state, and for an exit change whether it was switched in 管理节点.
    /// </summary>
    static class History
    {
        public const string Ok = "ok", Cut = "cut", Leak = "leak", Warn = "warn", Off = "off", Gap = "gap";
        /// <summary>Days of history.log kept: one more than the overview shows, for the state the first day starts in.</summary>
        public const int KeepDays = HistoryView.Days + 1;
        static readonly object Lock = new object();
        static List<HistoryEvent> _events;
        static string _state; // the last state written since the last start / stop / sleep

        /// <summary>Previews: these events instead of the file.</summary>
        public static List<HistoryEvent> PreviewEvents;

        static string FilePath { get { return Path.Combine(Paths.DataDir, "history.log"); } }

        /// <summary>The history's kind for a verdict; null for 正在检查 (no change recorded).</summary>
        public static string KindOf(Overall o)
        {
            switch (o)
            {
                case Overall.Protected: return Ok;
                case Overall.TunDown:
                case Overall.OverseasDown:
                case Overall.AllDown: return Cut;
                case Overall.Leak: return Leak;
                case Overall.Abnormal: return Warn;
                case Overall.Off:
                case Overall.NotDeployed: return Off;
                default: return null;
            }
        }

        /// <summary>Records the verdict's state when it differs from the last one (off while paused is its own state).</summary>
        public static void State(Overall o, bool paused = false)
        {
            string k = KindOf(o);
            if (k == null) return;
            string arg = k == Off && paused ? "paused" : "";
            lock (Lock)
            {
                Load();
                if (k + "|" + arg == _state) return;
                _state = k + "|" + arg;
                Append(new HistoryEvent { Time = DateTime.Now, Kind = k, Arg = arg });
            }
        }

        /// <summary>start (with the version), stop, sleep, exit (with "switched" when 管理节点 did it), or verge (Clash Verge's new version).</summary>
        public static void Mark(string kind, string arg = "")
        {
            lock (Lock)
            {
                Load();
                if (IsBreak(kind)) _state = null; // the next state is written again
                Append(new HistoryEvent { Time = DateTime.Now, Kind = kind, Arg = arg ?? "" });
            }
        }

        /// <summary>A protection state (ok, cut, leak, warn, off).</summary>
        public static bool IsState(string kind) { return kind == Ok || kind == Cut || kind == Leak || kind == Warn || kind == Off; }

        /// <summary>start, stop or sleep: the timeline has a gap until the next state.</summary>
        public static bool IsBreak(string kind) { return kind == "start" || kind == "stop" || kind == "sleep"; }

        static void Append(HistoryEvent e)
        {
            _events.Add(e);
            try
            {
                File.AppendAllText(FilePath, e.Time.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "\t" + e.Kind +
                    (e.Arg.Length > 0 ? "\t" + e.Arg : "") + "\n", new UTF8Encoding(false));
            }
            catch (Exception ex) { App.Log("history: " + ex.Message); }
        }

        static void Load()
        {
            if (_events != null) return;
            _events = new List<HistoryEvent>();
            DateTime keep = DateTime.Now.Date.AddDays(-KeepDays);
            int dropped = 0;
            try
            {
                if (File.Exists(FilePath))
                    foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
                    {
                        string[] p = line.Split('\t');
                        DateTime t;
                        if (p.Length < 2 || !DateTime.TryParseExact(p[0], "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue;
                        if (t < keep) { dropped++; continue; }
                        _events.Add(new HistoryEvent { Time = t, Kind = p[1], Arg = p.Length > 2 ? p[2] : "" });
                    }
                if (dropped > 0)
                    File.WriteAllLines(FilePath, _events.Select(e => e.Time.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "\t" + e.Kind +
                        (e.Arg.Length > 0 ? "\t" + e.Arg : "")), new UTF8Encoding(false));
            }
            catch (Exception ex) { App.Log("history: " + ex.Message); }
            // stable: a start and the state checked right after it are often in one second
            _events = _events.OrderBy(e => e.Time).ToList();
        }

        /// <summary>Every event kept (31 days), oldest first.</summary>
        public static List<HistoryEvent> Events()
        {
            if (PreviewEvents != null) return PreviewEvents;
            lock (Lock)
            {
                Load();
                return new List<HistoryEvent>(_events);
            }
        }

        /// <summary>
        /// The timeline from <paramref name="from"/> to <paramref name="to"/>: each stretch in one state.
        /// Before the first record, after stop or sleep and until the next state, it is a gap.
        /// </summary>
        public static List<HistorySpan> Spans(DateTime from, DateTime to, out List<HistoryEvent> exits)
        {
            var spans = new List<HistorySpan>();
            exits = new List<HistoryEvent>();
            string kind = Gap;
            DateTime at = from;
            foreach (HistoryEvent e in Events())
            {
                if (e.Kind == "exit") { if (e.Time >= from && e.Time <= to) exits.Add(e); continue; }
                if (!IsState(e.Kind) && !IsBreak(e.Kind)) continue; // verge, and kinds of later versions
                string next = IsBreak(e.Kind) ? Gap : e.Kind;
                if (e.Time <= from) { kind = next; continue; }
                if (e.Time >= to) break;
                if (next == kind) continue;
                spans.Add(new HistorySpan { From = at, To = e.Time, Kind = kind });
                at = e.Time;
                kind = next;
            }
            spans.Add(new HistorySpan { From = at, To = to, Kind = kind });
            // merge neighbours of one kind
            var merged = new List<HistorySpan>();
            foreach (HistorySpan s in spans)
            {
                if (s.To <= s.From) continue;
                if (merged.Count > 0 && merged[merged.Count - 1].Kind == s.Kind) merged[merged.Count - 1].To = s.To;
                else merged.Add(s);
            }
            return merged;
        }

        /// <summary>"3 分钟", "1 小时 20 分", "40 秒".</summary>
        public static string Duration(TimeSpan t)
        {
            if (t.TotalSeconds < 60) { int s = Math.Max(1, (int)t.TotalSeconds); return L.T(s + " 秒", s + " s"); }
            if (t.TotalMinutes < 60) { int mi = (int)Math.Round(t.TotalMinutes); return L.T(mi + " 分钟", mi + " min"); }
            int h = (int)t.TotalHours, m = t.Minutes;
            return L.T(h + " 小时" + (m > 0 ? " " + m + " 分" : ""), h + " h" + (m > 0 ? " " + m + " min" : ""));
        }

        public static string Describe(string kind)
        {
            switch (kind)
            {
                case Ok: return L.T("保护中", "Protected");
                case Cut: return L.T("断网（保护生效，未泄漏 IP）", "Cut off (protection worked, the IP did not leak)");
                case Leak: return L.T("IP 泄漏：海外网站看到了国内 IP", "IP leak: overseas sites saw the domestic IP");
                case Warn: return L.T("保护不完整", "Protection incomplete");
                case Off: return L.T("断网保护已关闭", "Protection off");
                default: return L.T("ClashGuard 未运行，或电脑处于睡眠状态", "ClashGuard not running, or the PC asleep");
            }
        }

        public static Color ColorOf(string kind)
        {
            switch (kind)
            {
                case Ok: return Theme.Accent;
                case Cut: return Theme.Warn;
                case Leak: return Theme.Bad;
                case Warn: return Theme.Mix(Theme.Warn, Theme.Bad, 0.35f);
                case Off: return Theme.Muted;
                default: return Theme.Hover;
            }
        }
    }

    /// <summary>What one day looked like: its stretches, and the figures the overview shows for it.</summary>
    sealed class HistoryDay
    {
        public DateTime From, To;  // midnight to midnight (to now for today)
        public List<HistorySpan> Spans = new List<HistorySpan>();
        public List<HistoryEvent> Exits = new List<HistoryEvent>();

        public TimeSpan Sum(Func<HistorySpan, bool> which) { return TimeSpan.FromSeconds(Spans.Where(which).Sum(s => s.Length.TotalSeconds)); }
        public TimeSpan Running { get { return Sum(s => s.Kind != History.Gap); } }
        public TimeSpan Ok { get { return Sum(s => s.Kind == History.Ok); } }
        /// <summary>Cuts of 20 seconds or more (shorter ones are a check catching up).</summary>
        public List<HistorySpan> Cuts { get { return Spans.Where(s => s.Kind == History.Cut && s.Length.TotalSeconds >= 20).ToList(); } }
        public int Leaks { get { return Spans.Count(s => s.Kind == History.Leak); } }
        public bool Warned { get { return Spans.Any(s => s.Kind == History.Warn); } }
        public bool Any { get { return Spans.Any(s => s.Kind != History.Gap); } }
        public int Switched { get { return Exits.Count(x => x.Arg == "switched"); } }
        public int Changed { get { return Exits.Count - Switched; } }

        /// <summary>The day's color in the strip: the worst that happened, gray when nothing was recorded.</summary>
        public Color Color
        {
            get
            {
                if (!Any) return Theme.Hover;
                if (Leaks > 0) return History.ColorOf(History.Leak);
                if (Warned) return History.ColorOf(History.Warn);
                if (Cuts.Count > 0) return History.ColorOf(History.Cut);
                if (Ok.TotalSeconds <= 0) return History.ColorOf(History.Off);
                return History.ColorOf(History.Ok);
            }
        }
    }

    /// <summary>
    /// 保护记录: the last 30 days as a strip of days colored by the worst that happened, the day
    /// picked in it (today at first) as a bar from 00:00 to 24:00 colored by state, and that day's
    /// four figures (time protected, cuts, leaks, exit IP changes). Hovering names a day or a stretch.
    /// </summary>
    sealed class HistoryView : Painted
    {
        public const int Days = 30;
        readonly HistoryDay[] _days = new HistoryDay[Days];
        int _sel = Days - 1;      // the day shown below the strip (the last is today)
        int _hotDay = -1;
        HistorySpan _hotSpan;
        DateTime _now;
        readonly ToolTip _tip = new ToolTip { InitialDelay = 200, ReshowDelay = 100 };

        /// <summary>A day was clicked in the strip (its midnight).</summary>
        public event Action<DateTime> DayPicked;

        /// <summary>The picked day (its midnight).</summary>
        public DateTime PickedDay { get { return _days[_sel].From; } }

        /// <summary>Picks <paramref name="day"/> when it is one of the 30 shown.</summary>
        public void Pick(DateTime day)
        {
            for (int i = 0; i < Days; i++)
                if (_days[i].From == day.Date) { _sel = i; _hotSpan = null; Invalidate(); return; }
        }

        public HistoryView(int width)
        {
            Theme.Tips(_tip);
            // No margin: a flow panel would place it 3 px in, and its right edge (with the ring around today) would be cut off.
            Margin = Padding.Empty;
            Width = width;
            Cursor = Cursors.Default;
            RefreshDays();
        }

        static int SmallH { get { return TextRenderer.MeasureText("0", Theme.Small).Height; } }
        int Gap { get { return Width >= Ui.Px(700) ? Ui.Px(4) : Ui.Px(2); } }
        int StripH { get { return Ui.Px(30); } }
        /// <summary>The ring around the picked day: its line width, and how far it reaches out of the cell.</summary>
        static float Ring { get { return Ui.Px(2); } }
        int TitleTop { get { return StripH + Ui.Px(6) + SmallH + Ui.Px(18); } }
        int TitleH { get { return TextRenderer.MeasureText("中", Theme.Strong).Height; } }
        int BarTop { get { return TitleTop + TitleH + Ui.Px(10); } }
        int BarH { get { return Ui.Px(20); } }
        int Per { get { return Width >= Ui.Px(820) ? 4 : 2; } }
        int StatH { get { return TextRenderer.MeasureText("中", Theme.H2).Height + SmallH + Ui.Px(2); } }
        int StatsTop { get { return BarTop + BarH + Ui.Px(6) + SmallH + Ui.Px(18); } }

        /// <summary>Reads the history again (the overview calls it with every render).</summary>
        public void RefreshDays()
        {
            _now = DateTime.Now;
            DateTime today = _now.Date;
            for (int i = 0; i < Days; i++)
            {
                DateTime from = today.AddDays(i - (Days - 1));
                DateTime to = i == Days - 1 ? _now : from.AddDays(1);
                var d = new HistoryDay { From = from, To = to };
                d.Spans = History.Spans(from, to, out d.Exits);
                _days[i] = d;
            }
            int rows = (4 + Per - 1) / Per;
            int h = StatsTop + rows * StatH + (rows - 1) * Ui.Px(12);
            if (Height != h) Height = h;
            Invalidate();
        }

        /// <summary>The 30 days together: for the line next to the picked day.</summary>
        string Summary()
        {
            TimeSpan running = TimeSpan.Zero, ok = TimeSpan.Zero;
            int cuts = 0, leaks = 0, changed = 0;
            foreach (HistoryDay d in _days)
            {
                running += d.Running;
                ok += d.Ok;
                cuts += d.Cuts.Count;
                leaks += d.Leaks;
                changed += d.Changed;
            }
            if (running.TotalSeconds <= 0) return L.T("近 30 天：暂无记录", "Last 30 days: no record yet");
            return L.T("近 30 天：保护正常 " + Percent(ok, running) + " · 断网 " + cuts + " 次 · IP 泄漏 " + leaks + " 次 · 出口 IP 变化 " + changed + " 次",
                       "Last 30 days: protected " + Percent(ok, running) + " · " + L.N("", cuts, "cut", "cuts") + " · " + L.N("", leaks, "IP leak", "IP leaks") + " · " + L.N("", changed, "exit IP change", "exit IP changes"));
        }

        RectangleF Cell(int i)
        {
            // In from each side by as much as the ring around the picked day reaches out (Ring), and a pixel of smoothing.
            float edge = Ring + Ui.Px(1), w = (Width - edge * 2 - Gap * (Days - 1)) / (float)Days;
            return new RectangleF(edge + i * (w + Gap), edge, w, StripH - edge * 2);
        }

        float X(HistoryDay d, DateTime t)
        {
            // the whole day across the bar, today too (its rest is empty)
            return (float)((t - d.From).TotalSeconds / 86400.0) * Width;
        }

        /// <summary>"12 月 4 日 周四" / "Thu, Dec 4".</summary>
        public static string DayName(DateTime d)
        {
            if (L.English) return d.ToString("ddd, MMM d", CultureInfo.InvariantCulture);
            string[] w = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
            return d.Month + " 月 " + d.Day + " 日 " + w[(int)d.DayOfWeek];
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            ClearBack(g);
            SmoothingMode old = g.SmoothingMode;
            const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            var huge = new Size(int.MaxValue, int.MaxValue);

            // the strip: one cell per day, the picked one ringed
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int i = 0; i < Days; i++)
            {
                RectangleF r = Cell(i);
                Color c = _days[i].Color;
                if (i == _hotDay && i != _sel) c = Theme.Mix(c, Theme.Text, 0.2f);
                using (GraphicsPath p = Theme.Round(r, Ui.Px(Theme.RadiusSm)))
                using (var b = new SolidBrush(c))
                    g.FillPath(b, p);
                if (i == _sel)
                {
                    float o = Ring;
                    using (GraphicsPath p = Theme.Round(new RectangleF(r.X - o / 2, r.Y - o / 2, r.Width + o, r.Height + o), Ui.Px(Theme.RadiusSm) + o / 2))
                    using (var pen = new Pen(Theme.Text, o))
                        g.DrawPath(pen, p);
                }
            }
            g.SmoothingMode = old;

            // dates under the strip: every seventh day back from today, and 今天
            int ty = StripH + Ui.Px(6);
            string todayT = L.T("今天", "Today");
            Size todayS = TextRenderer.MeasureText(todayT, Theme.Small, huge, one);
            RectangleF last = Cell(Days - 1);
            int todayX = (int)Math.Min(Width - todayS.Width, last.X + last.Width / 2 - todayS.Width / 2f);
            TextRenderer.DrawText(g, todayT, Theme.Small, new Point(todayX, ty), _sel == Days - 1 ? Theme.Text : Theme.Muted, one);
            for (int i = Days - 1 - 7; i >= 0; i -= 7)
            {
                RectangleF r = Cell(i);
                string label = _days[i].From.ToString("MM-dd");
                Size ls = TextRenderer.MeasureText(label, Theme.Small, huge, one);
                int lx = (int)(r.X + r.Width / 2 - ls.Width / 2f);
                if (lx < 0) lx = 0;
                if (lx + ls.Width > todayX - Ui.Px(8)) continue;
                TextRenderer.DrawText(g, label, Theme.Small, new Point(lx, ty), i == _sel ? Theme.Text : Theme.Faint, one);
            }

            // the picked day: its name, and the 30 days in one line on the right
            HistoryDay d = _days[_sel];
            string title = DayName(d.From) + (_sel == Days - 1 ? L.T(" · 今天", " · today") : _sel == Days - 2 ? L.T(" · 昨天", " · yesterday") : "");
            Size ts = TextRenderer.MeasureText(title, Theme.Strong, huge, one);
            TextRenderer.DrawText(g, title, Theme.Strong, new Point(0, TitleTop), Theme.Text, one);
            string sum = Summary();
            int sw = Width - ts.Width - Ui.Px(24);
            if (sw > Ui.Px(120))
            {
                Size ss = TextRenderer.MeasureText(sum, Theme.Small, huge, one);
                int sy = TitleTop + (TitleH - ss.Height) / 2;
                TextRenderer.DrawText(g, sum, Theme.Small, new Rectangle(Width - Math.Min(ss.Width, sw), sy, Math.Min(ss.Width, sw), ss.Height), Theme.Muted, one | TextFormatFlags.EndEllipsis);
            }

            // its bar, 00:00 to 24:00: the track, then each stretch (at least 2 px, so a short cut still shows)
            var bar = new RectangleF(0, BarTop, Width, BarH);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath clip = Theme.Round(bar, Ui.Px(Theme.RadiusSm)))
            {
                using (var b = new SolidBrush(Theme.Hover)) g.FillPath(b, clip);
                Region was = g.Clip;
                g.SetClip(clip, CombineMode.Intersect);
                g.SmoothingMode = SmoothingMode.None;
                foreach (HistorySpan s in d.Spans)
                {
                    if (s.Kind == History.Gap) continue;
                    float x0 = X(d, s.From), x1 = Math.Max(X(d, s.To), x0 + Ui.Px(2));
                    Color c = s == _hotSpan ? Theme.Mix(History.ColorOf(s.Kind), Theme.Text, 0.25f) : History.ColorOf(s.Kind);
                    using (var b = new SolidBrush(c)) g.FillRectangle(b, x0, BarTop, x1 - x0, BarH);
                }
                // hours: a notch every six
                for (int hr = 6; hr < 24; hr += 6)
                {
                    float x = Width * hr / 24f;
                    using (var pen = new Pen(Theme.Bg)) g.DrawLine(pen, x, BarTop, x, BarTop + BarH);
                }
                g.Clip = was;
            }
            g.SmoothingMode = old;

            // hours under the bar; today: 现在 where the record ends
            int hy = BarTop + BarH + Ui.Px(6);
            var marks = new List<KeyValuePair<float, string>>();
            for (int hr = 0; hr <= 24; hr += 6) marks.Add(new KeyValuePair<float, string>(Width * hr / 24f, hr.ToString("00") + ":00"));
            float nowX = -1;
            if (_sel == Days - 1)
            {
                nowX = X(d, _now);
                using (var pen = new Pen(Theme.Text, Ui.Px(2))) g.DrawLine(pen, nowX, BarTop - Ui.Px(3), nowX, BarTop + BarH + Ui.Px(3));
            }
            string nowT = L.T("现在", "Now");
            Size nowS = TextRenderer.MeasureText(nowT, Theme.Small, huge, one);
            int nowL = nowX < 0 ? -1 : (int)Math.Max(0, Math.Min(Width - nowS.Width, nowX - nowS.Width / 2f));
            foreach (KeyValuePair<float, string> m in marks)
            {
                Size ls = TextRenderer.MeasureText(m.Value, Theme.Small, huge, one);
                int lx = (int)Math.Max(0, Math.Min(Width - ls.Width, m.Key - ls.Width / 2f));
                if (nowL >= 0 && lx < nowL + nowS.Width + Ui.Px(6) && lx + ls.Width + Ui.Px(6) > nowL) continue;
                TextRenderer.DrawText(g, m.Value, Theme.Small, new Point(lx, hy), Theme.Faint, one);
            }
            if (nowL >= 0) TextRenderer.DrawText(g, nowT, Theme.Small, new Point(nowL, hy), Theme.Muted, one);

            // the day's figures
            TimeSpan running = d.Running, ok = d.Ok;
            List<HistorySpan> cuts = d.Cuts;
            int leaks = d.Leaks, switched = d.Switched, changed = d.Changed;
            bool any = d.Any;
            var stats = new List<Tuple<Color, string, string>>
            {
                Tuple.Create(any ? Theme.Accent : Theme.Faint, !any ? "—" : Percent(ok, running),
                    !any ? L.T("这一天没有记录", "No record this day") : L.T("运行 " + History.Duration(running) + "，期间保护正常", "Protected through " + History.Duration(running) + " of running")),
                Tuple.Create(cuts.Count > 0 ? Theme.Warn : any ? Theme.Accent : Theme.Faint, L.N(cuts.Count + " 次断网", cuts.Count, "cut", "cuts"),
                    cuts.Count > 0 ? L.T("最长 " + History.Duration(cuts.Max(c => c.Length)) + "，未泄漏 IP", "Longest " + History.Duration(cuts.Max(c => c.Length)) + ", the IP did not leak")
                                   : any ? L.T("代理始终可用", "The proxy worked throughout") : "—"),
                Tuple.Create(leaks > 0 ? Theme.Bad : any ? Theme.Accent : Theme.Faint, L.N(leaks + " 次 IP 泄漏", leaks, "IP leak", "IP leaks"),
                    leaks > 0 ? L.T("海外网站看到过国内 IP", "Overseas sites saw the domestic IP") : any ? L.T("海外网站未看到国内 IP", "Overseas sites did not see the domestic IP") : "—"),
                Tuple.Create(changed > 0 ? Theme.Info : any ? Theme.Accent : Theme.Faint, L.N(changed + " 次出口 IP 变化", changed, "exit IP change", "exit IP changes"),
                    changed > 0 ? L.T("非手动切换", "Not switched by hand") + (switched > 0 ? L.T("；手动切换 " + switched + " 次", "; switched by hand " + switched + "×") : "")
                                : switched > 0 ? L.T("在管理节点中手动切换 " + switched + " 次", "Switched by hand in Nodes " + switched + "×") : any ? L.T("出口 IP 未变化", "The exit IP did not change") : "—"),
            };
            int per = Per, cw = Width / per, y0 = StatsTop;
            for (int i = 0; i < stats.Count; i++)
            {
                int x = (i % per) * cw, y = y0 + (i / per) * (StatH + Ui.Px(12));
                int dot = Ui.Px(8), vh = TextRenderer.MeasureText("中", Theme.H2).Height;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(stats[i].Item1)) g.FillEllipse(b, x, y + (vh - dot) / 2f, dot, dot);
                g.SmoothingMode = old;
                int tx = x + dot + Ui.Px(8), tw = cw - (tx - x) - Ui.Px(12);
                TextRenderer.DrawText(g, stats[i].Item2, Theme.H2, new Rectangle(tx, y, tw, vh), Theme.Text, one | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, stats[i].Item3, Theme.Small, new Rectangle(tx, y + vh + Ui.Px(2), tw, StatH - vh), Theme.Muted, one | TextFormatFlags.EndEllipsis);
            }
        }

        static string Percent(TimeSpan part, TimeSpan whole)
        {
            if (whole.TotalSeconds <= 0) return "—";
            double p = 100 * part.TotalSeconds / whole.TotalSeconds;
            return (p >= 99.95 ? "100" : p >= 99 ? p.ToString("0.0") : p.ToString("0")) + "%";
        }

        int DayAt(Point p)
        {
            if (p.Y < 0 || p.Y > StripH) return -1;
            for (int i = 0; i < Days; i++)
            {
                RectangleF r = Cell(i);
                if (p.X >= r.X - Gap / 2f && p.X <= r.Right + Gap / 2f) return i;
            }
            return -1;
        }

        HistorySpan SpanAt(Point p)
        {
            if (p.Y < BarTop || p.Y > BarTop + BarH) return null;
            HistoryDay d = _days[_sel];
            HistorySpan hit = null;
            foreach (HistorySpan s in d.Spans)
            {
                float x0 = X(d, s.From), x1 = Math.Max(X(d, s.To), x0 + Ui.Px(2));
                if (p.X >= x0 - 1 && p.X <= x1 + 1) { hit = s; if (s.Kind != History.Gap) break; }
            }
            return hit;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int day = DayAt(e.Location);
            HistorySpan span = day < 0 ? SpanAt(e.Location) : null;
            Cursor = day >= 0 ? Cursors.Hand : Cursors.Default;
            if (day == _hotDay && span == _hotSpan) return;
            _hotDay = day;
            _hotSpan = span;
            Invalidate();
            if (day >= 0)
            {
                HistoryDay d = _days[day];
                string text = DayName(d.From) + (day == Days - 1 ? L.T("（今天）", " (today)") : "") + "\n";
                if (!d.Any) text += L.T("没有记录：ClashGuard 未运行，或电脑处于睡眠状态", "No record: ClashGuard was not running, or the PC was asleep");
                else
                {
                    List<HistorySpan> cuts = d.Cuts;
                    if (L.English)
                        text += "Ran " + History.Duration(d.Running) + ", protected " + Percent(d.Ok, d.Running) + "\n" +
                                L.N("", cuts.Count, "cut", "cuts") + (cuts.Count > 0 ? " (longest " + History.Duration(cuts.Max(c => c.Length)) + ")" : "") +
                                ", " + L.N("", d.Leaks, "IP leak", "IP leaks") + ", " + L.N("", d.Changed, "exit IP change", "exit IP changes");
                    else
                        text += "运行 " + History.Duration(d.Running) + "，保护正常 " + Percent(d.Ok, d.Running) + "\n" +
                                "断网 " + cuts.Count + " 次" + (cuts.Count > 0 ? "（最长 " + History.Duration(cuts.Max(c => c.Length)) + "）" : "") +
                                "，IP 泄漏 " + d.Leaks + " 次，出口 IP 变化 " + d.Changed + " 次";
                }
                RectangleF r = Cell(day);
                _tip.Show(text, this, (int)r.X, StripH + Ui.Px(8));
            }
            else if (span != null)
            {
                HistoryDay d = _days[_sel];
                string text = span.From.ToString("HH:mm") + " – " + (span.To >= _now.AddSeconds(-1) ? L.T("现在", "now") : span.To >= d.From.AddDays(1) ? "24:00" : span.To.ToString("HH:mm")) +
                              "  " + History.Describe(span.Kind) + L.T("，", ", ") + History.Duration(span.Length);
                _tip.Show(text, this, e.X + Ui.Px(12), BarTop + BarH + Ui.Px(6));
            }
            else _tip.Hide(this);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int day = DayAt(e.Location);
            if (day < 0 || day == _sel) return;
            _sel = day;
            _hotSpan = null;
            Invalidate();
            if (DayPicked != null) DayPicked(_days[_sel].From);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hotDay = -1;
            _hotSpan = null;
            _tip.Hide(this);
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }
    }
}
