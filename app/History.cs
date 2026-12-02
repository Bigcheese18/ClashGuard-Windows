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
        /// <summary>A state (ok, cut, leak, warn, off), or start, stop, sleep, exit.</summary>
        public string Kind = "";
        /// <summary>For exit: "switched" when it was 管理节点, else "".</summary>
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
    /// What the protection did over the last days, for 过去 24 小时 on the overview: a line in
    /// history.log (data folder) each time the state changes, when an exit IP changes, and when
    /// ClashGuard starts, exits or the PC sleeps. Kept 8 days. No IPs and no node names: the state,
    /// and for an exit change whether it was switched in 管理节点.
    /// </summary>
    static class History
    {
        public const string Ok = "ok", Cut = "cut", Leak = "leak", Warn = "warn", Off = "off", Gap = "gap";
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

        /// <summary>Records the verdict's state when it differs from the last one.</summary>
        public static void State(Overall o)
        {
            string k = KindOf(o);
            if (k == null) return;
            lock (Lock)
            {
                Load();
                if (k == _state) return;
                _state = k;
                Append(new HistoryEvent { Time = DateTime.Now, Kind = k });
            }
        }

        /// <summary>start, stop, sleep, or exit (with "switched" when 管理节点 did it).</summary>
        public static void Mark(string kind, string arg = "")
        {
            lock (Lock)
            {
                Load();
                if (kind != "exit") _state = null; // the next state is written again
                Append(new HistoryEvent { Time = DateTime.Now, Kind = kind, Arg = arg ?? "" });
            }
        }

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
            DateTime keep = DateTime.Now.AddDays(-8);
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
            _events.Sort((a, b) => a.Time.CompareTo(b.Time));
        }

        static List<HistoryEvent> Events()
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
                string next = e.Kind == "start" || e.Kind == "stop" || e.Kind == "sleep" ? Gap : e.Kind;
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
            if (t.TotalSeconds < 60) return Math.Max(1, (int)t.TotalSeconds) + " 秒";
            if (t.TotalMinutes < 60) return (int)Math.Round(t.TotalMinutes) + " 分钟";
            int h = (int)t.TotalHours, m = t.Minutes;
            return h + " 小时" + (m > 0 ? " " + m + " 分" : "");
        }

        public static string Describe(string kind)
        {
            switch (kind)
            {
                case Ok: return "保护中";
                case Cut: return "断网（保护起作用，没有漏 IP）";
                case Leak: return "漏 IP：海外网站看到了国内 IP";
                case Warn: return "保护不完整";
                case Off: return "断网保护关着";
                default: return "ClashGuard 没运行，或电脑在睡眠";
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

    /// <summary>
    /// 过去 24 小时: the timeline as one bar colored by state, the hours under it, and four
    /// figures (time protected, cuts, leaks, exit IP changes). Hovering the bar names the stretch.
    /// </summary>
    sealed class HistoryView : Painted
    {
        const int Hours = 24;
        List<HistorySpan> _spans = new List<HistorySpan>();
        List<HistoryEvent> _exits = new List<HistoryEvent>();
        DateTime _from, _to;
        readonly ToolTip _tip = new ToolTip { InitialDelay = 200, ReshowDelay = 100 };
        HistorySpan _hot;

        public HistoryView(int width)
        {
            Theme.Tips(_tip);
            Width = width;
            Refresh24();
        }

        int BarH { get { return Ui.Px(20); } }
        int Per { get { return Width >= Ui.Px(820) ? 4 : 2; } }
        int StatH { get { return TextRenderer.MeasureText("中", Theme.H2).Height + TextRenderer.MeasureText("中", Theme.Small).Height + Ui.Px(2); } }
        int StatsTop { get { return BarH + Ui.Px(6) + TextRenderer.MeasureText("0", Theme.Small).Height + Ui.Px(18); } }

        /// <summary>Reads the history again (the overview calls it with every render).</summary>
        public void Refresh24()
        {
            _to = DateTime.Now;
            _from = _to.AddHours(-Hours);
            _spans = History.Spans(_from, _to, out _exits);
            int rows = (4 + Per - 1) / Per;
            int h = StatsTop + rows * StatH + (rows - 1) * Ui.Px(12);
            if (Height != h) Height = h;
            Invalidate();
        }

        float X(DateTime t) { return (float)((t - _from).TotalSeconds / (_to - _from).TotalSeconds) * Width; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            ClearBack(g);
            var bar = new Rectangle(0, 0, Width, BarH);
            // the bar: the track, then each stretch (at least 2 px, so a short cut still shows)
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath clip = Theme.Round(new RectangleF(0, 0, Width, BarH), Ui.Px(Theme.RadiusSm)))
            {
                using (var b = new SolidBrush(Theme.Hover)) g.FillPath(b, clip);
                Region was = g.Clip;
                g.SetClip(clip, CombineMode.Intersect);
                g.SmoothingMode = SmoothingMode.None;
                foreach (HistorySpan s in _spans)
                {
                    if (s.Kind == History.Gap) continue;
                    float x0 = X(s.From), x1 = Math.Max(X(s.To), x0 + Ui.Px(2));
                    Color c = s == _hot ? Theme.Mix(History.ColorOf(s.Kind), Theme.Text, 0.25f) : History.ColorOf(s.Kind);
                    using (var b = new SolidBrush(c)) g.FillRectangle(b, x0, 0, x1 - x0, BarH);
                }
                g.Clip = was;
            }
            g.SmoothingMode = old;

            // hours under the bar: every six hours, and 现在 at the right end
            const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            int ty = BarH + Ui.Px(6);
            Size now = TextRenderer.MeasureText("现在", Theme.Small, new Size(int.MaxValue, int.MaxValue), one);
            TextRenderer.DrawText(g, "现在", Theme.Small, new Point(Width - now.Width, ty), Theme.Muted, one);
            DateTime tick = new DateTime(_from.Year, _from.Month, _from.Day, _from.Hour, 0, 0).AddHours(1);
            while (tick.Hour % 6 != 0) tick = tick.AddHours(1);
            for (; tick < _to; tick = tick.AddHours(6))
            {
                float x = X(tick);
                string label = tick.ToString("HH:mm");
                Size ls = TextRenderer.MeasureText(label, Theme.Small, new Size(int.MaxValue, int.MaxValue), one);
                int lx = (int)(x - ls.Width / 2f);
                if (lx < 0 || lx + ls.Width > Width - now.Width - Ui.Px(8)) continue;
                using (var pen = new Pen(Theme.Bg)) g.DrawLine(pen, x, 0, x, BarH); // a notch in the bar
                TextRenderer.DrawText(g, label, Theme.Small, new Point(lx, ty), Theme.Faint, one);
            }

            // the figures
            bool any = _spans.Any(s => s.Kind != History.Gap);
            TimeSpan running = Sum(s => s.Kind != History.Gap), ok = Sum(s => s.Kind == History.Ok);
            List<HistorySpan> cuts = _spans.Where(s => s.Kind == History.Cut && s.Length.TotalSeconds >= 20).ToList();
            int leaks = _spans.Count(s => s.Kind == History.Leak);
            int switched = _exits.Count(x => x.Arg == "switched"), changed = _exits.Count - switched;
            var stats = new List<Tuple<Color, string, string>>
            {
                Tuple.Create(Theme.Accent, !any ? "—" : Percent(ok, running), !any ? "刚开始记录" : "运行的 " + History.Duration(running) + "里保护正常"),
                Tuple.Create(cuts.Count > 0 ? Theme.Warn : Theme.Accent, cuts.Count + " 次断网",
                    cuts.Count > 0 ? "最长 " + History.Duration(cuts.Max(c => c.Length)) + "，没有漏 IP" : "代理一直通着"),
                Tuple.Create(leaks > 0 ? Theme.Bad : Theme.Accent, leaks + " 次漏 IP", leaks > 0 ? "海外网站看到过国内 IP" : "海外网站没看到过国内 IP"),
                Tuple.Create(changed > 0 ? Theme.Info : Theme.Accent, changed + " 次出口 IP 变化",
                    changed > 0 ? "不是你切换的" + (switched > 0 ? "；你切换了 " + switched + " 次" : "")
                                : switched > 0 ? "你在管理节点切换了 " + switched + " 次" : "出口 IP 没变过"),
            };
            int per = Per, cw = Width / per, y0 = StatsTop;
            for (int i = 0; i < stats.Count; i++)
            {
                int x = (i % per) * cw, y = y0 + (i / per) * (StatH + Ui.Px(12));
                int d = Ui.Px(8), vh = TextRenderer.MeasureText("中", Theme.H2).Height;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(stats[i].Item1)) g.FillEllipse(b, x, y + (vh - d) / 2f, d, d);
                g.SmoothingMode = old;
                int tx = x + d + Ui.Px(8), tw = cw - (tx - x) - Ui.Px(12);
                TextRenderer.DrawText(g, stats[i].Item2, Theme.H2, new Rectangle(tx, y, tw, vh), Theme.Text, one | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, stats[i].Item3, Theme.Small, new Rectangle(tx, y + vh + Ui.Px(2), tw, StatH - vh), Theme.Muted, one | TextFormatFlags.EndEllipsis);
            }
        }

        TimeSpan Sum(Func<HistorySpan, bool> which)
        {
            return TimeSpan.FromSeconds(_spans.Where(which).Sum(s => s.Length.TotalSeconds));
        }

        static string Percent(TimeSpan part, TimeSpan whole)
        {
            if (whole.TotalSeconds <= 0) return "—";
            double p = 100 * part.TotalSeconds / whole.TotalSeconds;
            return (p >= 99.95 ? "100" : p >= 99 ? p.ToString("0.0") : p.ToString("0")) + "%";
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            HistorySpan hit = null;
            if (e.Y >= 0 && e.Y <= BarH)
                foreach (HistorySpan s in _spans)
                {
                    float x0 = X(s.From), x1 = Math.Max(X(s.To), x0 + Ui.Px(2));
                    if (e.X >= x0 - 1 && e.X <= x1 + 1) { hit = s; if (s.Kind != History.Gap) break; }
                }
            if (hit == _hot) return;
            _hot = hit;
            Invalidate();
            if (hit == null) { _tip.Hide(this); return; }
            string text = hit.From.ToString("HH:mm") + " – " + (hit.To >= _to.AddSeconds(-1) ? "现在" : hit.To.ToString("HH:mm")) +
                          "  " + History.Describe(hit.Kind) + "，" + History.Duration(hit.Length);
            _tip.Show(text, this, e.X + Ui.Px(12), BarH + Ui.Px(6));
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hot = null;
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
