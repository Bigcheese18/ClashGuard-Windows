using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace ClashGuard
{
    /// <summary>
    /// Pick how traffic leaves (经过住宅: 本机 → 跳板 → 住宅 → 网站, or 只用跳板:
    /// 本机 → 跳板 → 网站), add / remove jump nodes and pick the one in use, keep one or
    /// more residential exits and pick the one in use, and list the other
    /// residential addresses that anti-detect browsers connect to, without editing
    /// YAML and without turning protection off. Save = validate with the core →
    /// back up → write → restart Clash Verge → check it loaded and the internet works,
    /// offering to roll back if it does not.
    /// </summary>
    sealed class NodesForm : Form
    {
        const int WaitSeconds = 90;

        readonly TrayApp _app;
        readonly bool _preview;
        readonly string _path;
        ProfileEditor _ed;
        bool _busy;
        // The status line shows the pending changes (so it may be reset to "没有改动。").
        bool _pendingShown;
        readonly List<string> _addedJumps = new List<string>();
        readonly List<string> _addedExits = new List<string>();

        // The exit group as the running core sees it (which residential is in use), read in the background.
        string _liveNow;
        List<string> _liveExits;
        int _liveState, _liveGen; // 0 reading, 1 known, 2 core unreachable
        // While the core is unreachable it is asked again now and then, so the page recovers by itself.
        readonly System.Windows.Forms.Timer _liveRetry = new System.Windows.Forms.Timer { Interval = 4000 };
        // Results from the background that came before the window handle existed (BeginInvoke
        // cannot run them then); handed over once it is created.
        readonly List<Action> _uiQueue = new List<Action>();
        bool _uiReady, _liveAsking;
        // The jump group likewise (which jump is in use); null when unknown.
        string _liveJumpNow;
        List<string> _liveJumps;
        // The jump and the exit-group member picked to use. Like every change they wait for
        // 保存并生效 (after the profile changes, if any, are saved and loaded).
        string _switchJumpAfterSave, _switchExitAfterSave;
        // Jump nodes an earlier dev build put in the exit group one by one, converted on load.
        List<string> _migrated;

        readonly Label _lbInfo, _lbTitle;
        int _left;                        // the column's left edge: centered when the window is wide
        readonly Callout _lbStatus;
        readonly Panel _bottom;
        readonly FlowLayoutPanel _body;
        readonly Control _jumpListRow, _modeRow;
        readonly EntryList _lstJumps, _lstExits, _lstRoutes;
        readonly TextBox _tbJump, _tbExit, _tbRoute;
        readonly Label _lbPath, _lbAfter, _lbRouteHelp, _lbJumpHelp, _lbJumpAdd, _lbModeTitle;
        readonly RouteView _routeNow, _routeAfter;
        readonly Section _secJump, _secExit;
        // 直连 is picked (in use, or waiting for 保存并生效): the jumps are the exits themselves,
        // listed as one set, 直连节点; the residentials stay in the profile but are not shown.
        bool _directView;
        readonly StatusLine _hintMode, _hintJump, _hintExit, _hintRoute;
        readonly ChoiceCard _rbVia, _rbOnly;
        readonly FlatButton _btnUseJump, _btnRemoveJump, _btnAddJump, _btnUseExit, _btnRemoveExit, _btnAddExit, _btnExit,
                        _btnRemoveRoute, _btnAddRoute, _btnSave, _btnUndo, _btnClose, _btnTestJumps, _btnTestExits;

        /// <summary>A 测速 result for one node, shown in its row.</summary>
        sealed class DelayResult
        {
            public Mark Mark;
            public string Text, Tip;
        }

        readonly Dictionary<string, DelayResult> _delays = new Dictionary<string, DelayResult>();
        int _testsRunning;

        public NodesForm(TrayApp app, string profilePath)
        {
            _app = app;
            _preview = app == null;
            _path = profilePath;
            Text = "ClashGuard · 管理节点" + (_preview ? "（预览，不会写入）" : "");
            Theme.Window(this);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = Ui.Size(704, 900);
            MinimumSize = Ui.Size(600, 480);
            // The body scrolls: on a small or high-DPI screen, fit the window to it instead.
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            if (Height > wa.Height - Ui.Px(20)) Height = Math.Max(MinimumSize.Height, wa.Height - Ui.Px(20));

            int cw = Ui.Px(640);
            var header = new Panel { Dock = DockStyle.Top, Height = Ui.Px(78), BackColor = Theme.Rail };
            _lbTitle = new Label { Text = "管理节点", AutoSize = true, Font = Theme.Title, Location = new Point(Ui.Px(20), Ui.Px(12)) };
            header.Controls.Add(_lbTitle);
            _lbInfo = new Label
            {
                AutoSize = true, MaximumSize = new Size(cw, 0), ForeColor = Theme.Muted, UseMnemonic = false,
                Location = new Point(Ui.Px(22), Ui.Px(48)),
            };
            header.Controls.Add(_lbInfo);
            var headerLine = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border };

            _body = new RepaintingFlowPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
                Padding = Ui.Pad(20, 16, 20, 4),
            };

            // 1. the way out: now, after 保存并生效, and the two kinds (through a residential, or the jump alone)
            var mode = new Section(cw, "出口线路");
            int mw = mode.ContentWidth;
            _lbPath = Ui.Text("", mw, Theme.Muted, Ui.Pad(0, 0, 0, 6));
            _routeNow = new RouteView(mw);
            _lbAfter = Ui.Text("点「保存并生效」后：", mw, Theme.Accent, Ui.Pad(0, 6, 0, 4), Theme.Strong);
            _lbAfter.Visible = false;
            _routeAfter = new RouteView(mw) { Visible = false };
            mode.Add(_lbPath, _routeNow, _lbAfter, _routeAfter);
            _lbModeTitle = Ui.Text("出口方式（选好后点「保存并生效」）", mw, Theme.Text, Ui.Pad(0, 10, 0, 6), Theme.Strong);
            mode.Add(_lbModeTitle);
            int half = (mw - Ui.Px(10)) / 2;
            _rbVia = Choice("链式代理", "本机 → 跳板 → 住宅 → 网站\n网站看到的是住宅 IP", half, (s, e) => UseMode(false, true));
            _rbOnly = Choice("直连", "本机 → 节点 → 网站\n不用住宅，网站看到的是节点的 IP", half, (s, e) => UseMode(true, true));
            _rbVia.Margin = Ui.Pad(0, 0, 10, 4);
            _rbOnly.Margin = Ui.Pad(0, 0, 0, 4);
            _modeRow = Row(_rbVia, _rbOnly);
            mode.Add(_modeRow);
            _hintMode = Hint(mw);
            mode.Add(_hintMode);
            _body.Controls.Add(mode);

            // 2. jumps (chain mode), or the way to switch to chain (direct mode)
            var jump = _secJump = new Section(cw, "跳板节点");
            int jw = jump.ContentWidth;
            _lbJumpHelp = Ui.Text("", jw, Theme.Muted, Ui.Pad(0, 0, 0, 8));
            jump.Add(_lbJumpHelp);
            _lstJumps = List(jw, 3, "还没有跳板");
            jump.Add(_lstJumps);
            _btnUseJump = Btn("用这个", (s, e) => UseJump(), ButtonKind.Primary, Theme.GlyphCheck);
            _btnRemoveJump = Btn("删除", (s, e) => RemoveJump(), ButtonKind.Danger, Theme.GlyphDelete);
            _btnTestJumps = Btn("测速", (s, e) => TestDelays(true), ButtonKind.Secondary, Theme.GlyphSpeed);
            _jumpListRow = Row(_btnUseJump, _btnRemoveJump, _btnTestJumps);
            jump.Add(_jumpListRow);
            _lbJumpAdd = Ui.Text("", jw, Theme.Muted, Ui.Pad(0, 10, 0, 4), Theme.Small);
            jump.Add(_lbJumpAdd);
            _btnAddJump = Btn("添加", (s, e) => AddJump(), ButtonKind.Secondary, Theme.GlyphAdd);
            _btnAddJump.MinimumSize = new Size(Ui.Px(130), 0);
            _tbJump = Input(jump, "粘贴分享链接：hysteria2:// vless:// trojan:// ss:// vmess://", _btnAddJump);
            _hintJump = Hint(jw);
            jump.Add(_hintJump);
            _body.Controls.Add(jump);

            // 3. residential exits (through the jump); one in use
            var exit = _secExit = new Section(cw, "住宅出口", "可以放几个，一次只用一个。选中后点「用这个」，再点「保存并生效」切过去。");
            int xw = exit.ContentWidth;
            _lstExits = List(xw, 3, "还没有住宅出口");
            exit.Add(_lstExits);
            _btnUseExit = Btn("用这个", (s, e) => UseExit(), ButtonKind.Primary, Theme.GlyphCheck);
            _btnRemoveExit = Btn("删除", (s, e) => RemoveExit(), ButtonKind.Danger, Theme.GlyphDelete);
            _btnTestExits = Btn("测速", (s, e) => TestDelays(false), ButtonKind.Secondary, Theme.GlyphSpeed);
            exit.Add(Row(_btnUseExit, _btnRemoveExit, _btnTestExits));
            exit.Add(Ui.Text("添加或更换：host:端口:用户名:密码，或 socks5:// 链接", xw, Theme.Muted, Ui.Pad(0, 10, 0, 4), Theme.Small));
            _btnAddExit = Btn("添加为新出口", (s, e) => AddExit(), ButtonKind.Secondary, Theme.GlyphAdd);
            _btnExit = Btn("更换选中的", (s, e) => ReplaceExit(), ButtonKind.Secondary, Theme.GlyphSwitch);
            _tbExit = Input(exit, "host:端口:用户名:密码", _btnAddExit, _btnExit);
            _hintExit = Hint(xw);
            exit.Add(_hintExit);
            _body.Controls.Add(exit);

            // 4. routes
            var routes = new Section(cw, "指纹浏览器用的住宅");
            int rw = routes.ContentWidth;
            _lbRouteHelp = Ui.Text("", rw, Theme.Muted, Ui.Pad(0, 0, 0, 8));
            routes.Add(_lbRouteHelp);
            _lstRoutes = List(rw, 2, "没有");
            routes.Add(_lstRoutes);
            _btnRemoveRoute = Btn("删除选中的地址", (s, e) => RemoveRoute(), ButtonKind.Danger, Theme.GlyphDelete);
            routes.Add(Row(_btnRemoveRoute));
            routes.Add(Ui.Text("添加：住宅的 IP 或域名", rw, Theme.Muted, Ui.Pad(0, 10, 0, 4), Theme.Small));
            _btnAddRoute = Btn("添加", (s, e) => AddRoute(), ButtonKind.Secondary, Theme.GlyphAdd);
            _btnAddRoute.MinimumSize = new Size(Ui.Px(120), 0);
            _tbRoute = Input(routes, "例如 203.0.113.7 或 res.example.com", _btnAddRoute);
            _hintRoute = Hint(rw);
            routes.Add(_hintRoute);
            _body.Controls.Add(routes);

            // bottom: what 保存并生效 will do (or the result), and the buttons
            _bottom = new Panel { Dock = DockStyle.Bottom, Height = Ui.Px(120), BackColor = Theme.Rail };
            _bottom.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border });
            _lbStatus = new Callout(cw) { Margin = Padding.Empty };
            _btnClose = Btn("关闭", (s, e) => Close(), ButtonKind.Ghost);
            _btnSave = Btn("保存并生效", (s, e) => Save(), ButtonKind.Primary, Theme.GlyphSave);
            _btnUndo = Btn("撤销改动", (s, e) => Undo(), ButtonKind.Secondary, Theme.GlyphUndo);
            _bottom.Controls.Add(_lbStatus);
            _bottom.Controls.Add(_btnClose);
            _bottom.Controls.Add(_btnSave);
            _bottom.Controls.Add(_btnUndo);
            _bottom.Resize += (s, e) => LayoutBottom();
            _lbStatus.SizeChanged += (s, e) => LayoutBottom();

            Controls.Add(_body);
            Controls.Add(headerLine);
            Controls.Add(header);
            Controls.Add(_bottom);

            _tbJump.TextChanged += (s, e) => PreviewJump();
            _tbExit.TextChanged += (s, e) => PreviewExit();
            _tbRoute.TextChanged += (s, e) => PreviewRoute();
            _tbJump.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; AddJump(); } };
            _tbRoute.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; AddRoute(); } };
            _lstJumps.SelectedIndexChanged += (s, e) => UpdateButtons();
            _lstExits.SelectedIndexChanged += (s, e) => UpdateButtons();
            _lstRoutes.SelectedIndexChanged += (s, e) => UpdateButtons();
            _liveRetry.Tick += (s, e) =>
            {
                // Not while saving: that flow asks the core itself and reloads at the end.
                if (_liveState == 2 && !_busy && !_liveAsking && !IsDisposed) QueryLive(true);
                else if (_liveState != 2) _liveRetry.Stop();
            };

            Reload();
            Center();
            LayoutBottom();
        }

        // ------------------------------------------------------------ layout helpers

        static int ColumnWidth { get { return Ui.Px(640); } }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Center();
        }

        /// <summary>
        /// In a wide window (maximized, or inside the main window) the cards, the title over
        /// them and the bar under them line up in one column in the middle.
        /// </summary>
        void Center()
        {
            if (_body == null || _lbTitle == null) return;
            int pad = Ui.Px(20);
            int left = Math.Max(pad, (ClientSize.Width - ColumnWidth - SystemInformation.VerticalScrollBarWidth) / 2);
            if (left == _left) return;
            _left = left;
            _body.Padding = new Padding(left, Ui.Px(16), pad, Ui.Px(4));
            _lbTitle.Left = left;
            _lbInfo.Left = left + Ui.Px(2);
            LayoutBottom();
        }

        /// <summary>The status box over the buttons; the bottom bar grows with it.</summary>
        void LayoutBottom()
        {
            if (_bottom == null || _btnSave == null) return;
            int pad = Ui.Px(20);
            int left = Math.Max(pad, _left);
            int w = Math.Max(Ui.Px(200), Math.Min(ColumnWidth, _bottom.ClientSize.Width - left - pad));
            if (_lbStatus.Width != w) _lbStatus.Width = w;
            _lbStatus.Location = new Point(left, Ui.Px(14));
            int y = _lbStatus.Bottom + Ui.Px(12);
            _btnClose.Location = new Point(left + w - _btnClose.Width, y);
            _btnSave.Location = new Point(_btnClose.Left - Ui.Px(10) - _btnSave.Width, y);
            _btnUndo.Location = new Point(_btnSave.Left - Ui.Px(10) - _btnUndo.Width, y);
            int h = y + _btnSave.Height + Ui.Px(14);
            if (_bottom.Height != h) _bottom.Height = h;
        }

        static ChoiceCard Choice(string title, string desc, int width, EventHandler click)
        {
            var c = new ChoiceCard(title, desc, width);
            c.Click += click;
            return c;
        }

        /// <summary>A shown one-line result under a section, or nothing.</summary>
        static StatusLine Hint(int width)
        {
            var l = new StatusLine(width) { Margin = Ui.Pad(0, 6, 0, 0) };
            l.Set(null, "");
            return l;
        }

        EntryList List(int width, int rows, string empty)
        {
            var l = new EntryList(width, rows) { EmptyText = empty, Margin = Ui.Pad(0, 0, 0, 8) };
            l.Describe = Describe;
            return l;
        }

        EntryRow Describe(object o)
        {
            var j = o as JumpEntry;
            if (j != null)
                return WithDelay(new EntryRow
                {
                    Title = j.Name,
                    Detail = j.Dead ? "验收测试 9 用的死节点，不会被选用，不能删" : !j.IsProxy ? "是一个组" :
                             j.Type + " · " + j.Server + ":" + j.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Badge = j.InUse ? "正在用" : j.Pending ? "保存后用" : null,
                    BadgeMark = j.InUse ? Mark.Ok : Mark.Info,
                    Dim = j.Dead,
                }, j.Name);
            var x = o as ExitEntry;
            if (x != null)
                return WithDelay(new EntryRow
                {
                    Title = x.Name,
                    Detail = "住宅 SOCKS5 · " + x.Host + ":" + x.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                             (x.User.Length > 0 ? " · 账号 " + x.User : " · 无账号"),
                    Badge = x.InUse ? "正在用" : x.Pending ? "保存后用" : null,
                    BadgeMark = x.InUse ? Mark.Ok : Mark.Info,
                }, x.Name);
            var r = o as RouteEntry;
            if (r != null)
                return new EntryRow { Title = r.Host, Detail = r.IsExit ? "住宅出口的地址，不能删" : "连它时先走跳板", Badge = r.IsExit ? "出口" : null, BadgeMark = Mark.None };
            return null;
        }

        EntryRow WithDelay(EntryRow row, string name)
        {
            DelayResult d;
            if (_delays.TryGetValue(name, out d)) { row.Note = d.Text; row.NoteMark = d.Mark; row.NoteTip = d.Tip; }
            return row;
        }

        /// <summary>
        /// 测速: the latency through each jump, or through each residential (by way of the
        /// jump in use), asked of the running core. It only measures: nothing is selected,
        /// so the way out in use stays as it is.
        /// </summary>
        void TestDelays(bool jumps)
        {
            if (_ed == null || _ed.Problem != null) return;
            StatusLine hint = jumps ? _hintJump : _hintExit;
            if (_preview) { SetHint(hint, null, "预览模式不测速。"); return; }
            if (_liveState == 0) { SetHint(hint, null, "正在读取当前线路，请稍候再测速。"); return; }
            if (_liveState != 1) { SetHint(hint, false, "无法连接 Clash 内核，暂时无法测速。请确认 Clash Verge 已启动。"); return; }
            List<string> names = jumps ? _ed.Jumps.Where(j => !j.Dead && j.IsProxy).Select(j => j.Name).ToList()
                                       : _ed.Exits.Select(x => x.Name).ToList();
            List<string> live = jumps ? _liveJumps : _liveExits;
            int started = 0;
            foreach (string name in names)
            {
                if (live == null || !live.Contains(name))
                {
                    _delays[name] = new DelayResult { Mark = Mark.None, Text = "保存后才能测" };
                    continue;
                }
                _delays[name] = new DelayResult { Mark = Mark.Wait, Text = "测速中…" };
                started++;
                _testsRunning++;
                string n = name;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    string why;
                    int? ms = Verge.Delay(n, out why);
                    OnUi(() =>
                    {
                        _delays[n] = ms.HasValue
                            ? new DelayResult { Mark = ms.Value < 500 ? Mark.Ok : Mark.Warn, Text = ms.Value + " ms" }
                            : new DelayResult { Mark = Mark.Fail, Text = "不通", Tip = "测速没通过：" + why };
                        _testsRunning--;
                        _lstJumps.Invalidate();
                        _lstExits.Invalidate();
                        UpdateButtons();
                    });
                });
            }
            SetHint(hint, null, started == 0 ? "没有能测的节点（新加的要先「保存并生效」）。" :
                jumps ? "测的是经这个跳板打开网站要多久；只测不切换，正在用的跳板不变。"
                      : "测的是经现在的跳板、再经这个住宅打开网站要多久；只测不切换，正在用的住宅不变。");
            _lstJumps.Invalidate();
            _lstExits.Invalidate();
            UpdateButtons();
        }

        /// <summary>A text box with its buttons on the right, filling the section width.</summary>
        static TextBox Input(Section s, string placeholder, params FlatButton[] buttons)
        {
            int bw = 0;
            foreach (FlatButton b in buttons) bw += b.Width + Ui.Px(8);
            var box = new InputBox(s.ContentWidth - bw, placeholder) { Margin = Padding.Empty };
            var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Ui.Pad(0, 0, 0, 2) };
            row.Controls.Add(box);
            foreach (FlatButton b in buttons) { b.Margin = Ui.Pad(8, 1, 0, 0); row.Controls.Add(b); }
            s.Add(row);
            return box.Box;
        }

        static FlatButton Btn(string text, EventHandler click, ButtonKind kind = ButtonKind.Secondary, char glyph = '\0')
        {
            var b = new FlatButton(text, kind, glyph);
            b.Click += click;
            return b;
        }

        static FlowLayoutPanel Row(params Control[] cs)
        {
            var r = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Ui.Pad(0, 0, 0, 2) };
            foreach (Control c in cs) r.Controls.Add(c);
            return r;
        }

        /// <summary>Shows a one-line result under a section; an empty one takes no room.</summary>
        void SetHint(StatusLine l, bool? ok, string text)
        {
            l.Set(ok, text);
            // The sections below move; repaint so no stale copy stays on screen.
            _body.PerformLayout();
            _body.Invalidate(true);
        }

        // ------------------------------------------------------------ state

        void Reload()
        {
            _addedJumps.Clear();
            _addedExits.Clear();
            _delays.Clear(); // after a save the route (and so every latency) may differ
            _switchJumpAfterSave = _switchExitAfterSave = null;
            _migrated = null;
            try { _ed = ProfileEditor.Load(_path); }
            catch (Exception e)
            {
                _ed = null;
                _lbInfo.Text = "读不了配置文件：" + e.Message;
            }
            SetHint(_hintMode, null, "");
            // An earlier dev build listed jump nodes in the exit group one by one: convert to the
            // jump group (pending, saved with 保存并生效). QueryLive keeps the one in use.
            if (_ed != null && _ed.Problem == null && _ed.Chain && _ed.JumpProblem == null && _ed.LegacyJumpExits.Count > 0)
            {
                var legacy = new List<string>(_ed.LegacyJumpExits);
                try
                {
                    _ed.AddJumpOnlyOption();
                    _migrated = legacy;
                    SetHint(_hintMode, true, "配置是上个测试版的写法，已经替你改好，点「保存并生效」写进配置");
                }
                catch (Exception e) { SetHint(_hintMode, false, e.Message); }
            }
            // A profile made before the templates had UDP rules: UDP to overseas sites (QUIC, WebRTC)
            // leaves DIRECT with the real IP. Add the rules the same way (pending, listed in the
            // status below, saved with 保存并生效).
            if (_ed != null && _ed.Problem == null && _ed.UdpGuardMissing)
            {
                try { _ed.AddUdpGuard(); }
                catch (Exception e) { App.Log("udp guard: " + e.Message); }
            }
            SetHint(_hintJump, null, "");
            SetHint(_hintExit, null, "");
            SetHint(_hintRoute, null, "");
            Render();
            QueryLive();
        }

        /// <summary>
        /// Asks the running core which residential and which jump are in use, then re-renders.
        /// <paramref name="retry"/>: asked again while the core is unreachable; the page keeps
        /// saying so until the core answers, and nothing is drawn when it still does not.
        /// </summary>
        void QueryLive(bool retry = false)
        {
            if (_preview || _ed == null || _ed.Problem != null) return;
            string group = _ed.ExitGroup;
            string jumpGroup = _ed.Chain && _ed.JumpProblem == null ? _ed.JumpGroup : null;
            int gen = ++_liveGen;
            if (!retry) _liveState = 0;
            _liveAsking = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<string> all, jumps = null;
                string now = Verge.GroupNow(group, out all);
                string jumpNow = jumpGroup != null && all != null ? Verge.GroupNow(jumpGroup, out jumps) : null;
                OnUi(() =>
                {
                    if (gen != _liveGen) return;
                    _liveAsking = false;
                    if (all == null) _liveRetry.Start();
                    else _liveRetry.Stop();
                    if (retry && all == null && _liveState == 2) return;
                    _liveNow = now;
                    _liveExits = all;
                    _liveJumpNow = jumps != null ? jumpNow : null;
                    _liveJumps = jumps;
                    _liveState = all != null ? 1 : 2;
                    // Converted from the old layout while a jump node is in use directly:
                    // after the save, select that jump in the jump group and 只用跳板.
                    if (_migrated != null && now != null && _migrated.Contains(now) && _switchExitAfterSave == null && _ed.Dirty)
                    {
                        _switchExitAfterSave = _ed.JumpGroup;
                        if (jumpNow != now) _switchJumpAfterSave = now;
                    }
                    // A pick the core already uses is nothing to do.
                    if (now != null && _switchExitAfterSave == now) _switchExitAfterSave = null;
                    if (_liveJumpNow != null && _switchJumpAfterSave == _liveJumpNow) _switchJumpAfterSave = null;
                    Render();
                });
            });
        }

        /// <summary>True when the exit-group member is the jump alone (the jump group, or an old-style jump node).</summary>
        bool IsJumpOnly(string member)
        {
            return member != null && _ed != null && _ed.Chain && (member == _ed.JumpGroup || _ed.Jumps.Any(j => j.Name == member));
        }

        /// <summary>An exit-group member for messages.</summary>
        string ExitLabel(string name)
        {
            return IsJumpOnly(name) ? "「直连」" : "住宅「" + name + "」";
        }

        /// <summary>A jump or exit picked, waiting for 保存并生效.</summary>
        bool PendingSwitch { get { return _switchJumpAfterSave != null || _switchExitAfterSave != null; } }

        /// <summary>Anything for 保存并生效 to do.</summary>
        bool Pending { get { return _ed != null && (_ed.Dirty || PendingSwitch); } }

        /// <summary>What 保存并生效 will do, one line each.</summary>
        List<string> PendingItems()
        {
            var items = _ed != null ? new List<string>(_ed.Changes) : new List<string>();
            if (_switchJumpAfterSave != null) items.Add("切到" + JumpLabel(_switchJumpAfterSave));
            if (_switchExitAfterSave != null) items.Add("切到" + ExitLabel(_switchExitAfterSave));
            return items;
        }

        /// <summary>A way out as a path: through <paramref name="jump"/> (null: unknown) to the exit-group member.</summary>
        string Route(string exit, string jump)
        {
            string j = jump != null ? "跳板「" + jump + "」" : "跳板";
            if (!_ed.Chain) return "本机 → 住宅「" + exit + "」 → 网站";
            if (exit == _ed.JumpGroup) return "本机 → " + (jump != null ? "节点「" + jump + "」" : "节点") + " → 网站";
            if (IsJumpOnly(exit)) return "本机 → 节点「" + exit + "」 → 网站";
            return "本机 → " + j + " → 住宅「" + exit + "」 → 网站";
        }

        /// <summary>The same path as hops for a <see cref="RouteView"/>.</summary>
        List<KeyValuePair<RouteView.Hop, string>> Hops(string exit, string jump)
        {
            var h = new List<KeyValuePair<RouteView.Hop, string>>();
            h.Add(new KeyValuePair<RouteView.Hop, string>(RouteView.Hop.End, "本机"));
            string j = jump != null ? "跳板 · " + jump : "跳板";
            if (!_ed.Chain) h.Add(new KeyValuePair<RouteView.Hop, string>(RouteView.Hop.Residential, "住宅 · " + exit));
            else if (exit == _ed.JumpGroup) h.Add(new KeyValuePair<RouteView.Hop, string>(RouteView.Hop.Jump, jump != null ? "节点 · " + jump : "节点"));
            else if (IsJumpOnly(exit)) h.Add(new KeyValuePair<RouteView.Hop, string>(RouteView.Hop.Jump, "节点 · " + exit));
            else
            {
                h.Add(new KeyValuePair<RouteView.Hop, string>(RouteView.Hop.Jump, j));
                h.Add(new KeyValuePair<RouteView.Hop, string>(RouteView.Hop.Residential, "住宅 · " + exit));
            }
            h.Add(new KeyValuePair<RouteView.Hop, string>(RouteView.Hop.End, "网站"));
            return h;
        }

        /// <summary>The way out after 保存并生效, when a switch is picked; else "".</summary>
        string AfterText()
        {
            if (!PendingSwitch || _ed == null || _ed.Problem != null) return "";
            string exit = _switchExitAfterSave ?? (_liveState == 1 ? _liveNow : null);
            string jump = _switchJumpAfterSave ?? _liveJumpNow;
            if (exit == null) return "保存后：切到" + JumpLabel(jump);
            return "保存后：" + Route(exit, jump);
        }

        /// <summary>The line over the route: the state when the route is unknown, else a note on it.</summary>
        string PathNote(out bool known)
        {
            known = false;
            if (_ed == null || _ed.Problem != null) return "";
            if (_preview && _liveState != 1) return "预览模式：不读取 Clash 内核，不显示当前线路。";
            if (_liveState == 0) return "正在读取当前线路…";
            if (_liveState == 2) return "无法连接 Clash 内核，暂时读取不到当前线路。请确认 Clash Verge 已启动，连接恢复后本页会自动刷新。";
            if (_liveNow == null) return "Clash 内核没有返回正在使用的节点，暂时无法显示当前线路。";
            known = true;
            if (!_ed.Chain) return "现在用的线路（只用住宅，没有跳板）：";
            if (IsJumpOnly(_liveNow)) return "现在用的线路（直连，网站看到的是这个节点的 IP）：";
            return "现在用的线路：";
        }

        void Render()
        {
            bool ok = _ed != null && _ed.Problem == null;
            bool chain = ok && _ed.Chain;
            bool direct = ok && !_ed.Chain;
            bool jumpsOk = chain && _ed.JumpProblem == null;
            // The cards and the lists show the pick (in use, or waiting for 保存并生效).
            string pick = _switchExitAfterSave ?? (_liveState == 1 ? _liveNow : null);
            bool only = IsJumpOnly(pick);
            _directView = jumpsOk && only;
            if (_ed != null)
            {
                _lbInfo.Text = _ed.Problem != null
                    ? "此配置无法在这里修改：" + _ed.Problem + "\n（" + Path.GetFileName(_path) + "）"
                    : "配置文件 " + Path.GetFileName(_path) + " · " +
                      (_ed.NoResidential ? "直连（本机 → 节点 → 网站，还没有住宅）" : _directView ? "直连（本机 → 节点 → 网站）" :
                       _ed.Chain ? "链式代理（本机 → 跳板 → 住宅）" : "只用住宅（本机 → 住宅，没有跳板）") +
                      " · 改动点「保存并生效」才会用上";
                _lbInfo.ForeColor = _ed.Problem != null ? Theme.BadText : Theme.Muted;
            }
            _body.Enabled = ok;

            _lstJumps.Visible = !direct;
            _jumpListRow.Visible = !direct;
            _secJump.Title = _directView ? "直连节点" : "跳板节点";
            // With no residential yet its card stays, to add one (链式代理 needs it).
            _secExit.Visible = !_directView || _ed.Exits.Count == 0;
            bool known;
            _lbPath.Text = PathNote(out known);
            _lbPath.ForeColor = known ? Theme.Muted : _liveState == 2 ? Theme.WarnText : Theme.Muted;
            _lbPath.Visible = _lbPath.Text.Length > 0;
            if (known) _routeNow.Set(Hops(_liveNow, _liveJumpNow));
            _routeNow.Visible = known;
            // After 保存并生效: the new path when it can be drawn, else the line.
            string after = AfterText();
            string afterExit = PendingSwitch && ok ? _switchExitAfterSave ?? (_liveState == 1 ? _liveNow : null) : null;
            if (afterExit != null)
            {
                _lbAfter.Text = "点「保存并生效」后：";
                _routeAfter.Set(Hops(afterExit, _switchJumpAfterSave ?? _liveJumpNow), true);
            }
            else _lbAfter.Text = after;
            _lbAfter.Visible = after.Length > 0;
            _routeAfter.Visible = afterExit != null;
            _modeRow.Visible = _lbModeTitle.Visible = jumpsOk;
            _rbOnly.Checked = only;
            _rbVia.Checked = !only && ok && pick != null && _ed.Exits.Any(x => x.Name == pick);
            // Deployed with 「只用跳板」: 经过住宅 waits for a residential.
            string via = ok && _ed.Exits.Count == 0
                ? "本机 → 跳板 → 住宅 → 网站\n还没有住宅：先在下面「住宅出口」里加一个"
                : "本机 → 跳板 → 住宅 → 网站\n网站看到的是住宅 IP";
            if (_rbVia.Description != via) _rbVia.Description = via;
            int jsel = _lstJumps.SelectedIndex;
            _lstJumps.BeginUpdate();
            _lstJumps.Items.Clear();
            if (chain)
                foreach (JumpEntry j in _ed.Jumps)
                {
                    j.InUse = _liveState == 1 && _liveJumpNow != null && j.Name == _liveJumpNow;
                    j.Pending = j.Name == _switchJumpAfterSave;
                    _lstJumps.Items.Add(j);
                }
            if (jsel >= 0 && jsel < _lstJumps.Items.Count) _lstJumps.SelectedIndex = jsel;
            _lstJumps.EndUpdate();
            if (direct)
            {
                _lbJumpHelp.Text = "现在是只用住宅，没有跳板。粘贴一个跳板的分享链接，点「改成链式代理」再保存，就变成 本机 → 跳板 → 住宅。";
                _lbJumpHelp.ForeColor = Theme.Muted;
                _lbJumpAdd.Text = "跳板分享链接";
                _btnAddJump.Text = "改成链式代理";
            }
            else if (_directView)
            {
                _lbJumpHelp.Text = "直接用选中的节点当出口，网站看到的是这个节点的 IP。选中后点「用这个」，再点「保存并生效」切过去。" +
                                   (_ed.Exits.Count > 0 ? "\n住宅出口都还在，选上面的「链式代理」就会显示。" : "");
                _lbJumpHelp.ForeColor = Theme.Muted;
                _lbJumpAdd.Text = "添加节点：粘贴分享链接";
                _btnAddJump.Text = "添加";
            }
            else
            {
                // Only a problem is shown here; the route and 「正在用」 say the rest.
                _lbJumpHelp.Text = ok && _ed.JumpProblem != null ? _ed.JumpProblem : "";
                _lbJumpHelp.ForeColor = Theme.BadText;
                _lbJumpAdd.Text = "添加跳板：粘贴分享链接";
                _btnAddJump.Text = "添加";
            }
            _lbJumpHelp.Visible = _lbJumpHelp.Text.Length > 0;

            int sel = _lstExits.SelectedIndex;
            _lstExits.BeginUpdate();
            _lstExits.Items.Clear();
            if (ok)
                foreach (ExitEntry x in _ed.Exits)
                {
                    x.InUse = _liveState == 1 && x.Name == _liveNow;
                    x.Pending = x.Name == _switchExitAfterSave;
                    _lstExits.Items.Add(x);
                }
            if (sel >= 0 && sel < _lstExits.Items.Count) _lstExits.SelectedIndex = sel;
            else if (_lstExits.Items.Count == 1) _lstExits.SelectedIndex = 0;
            _lstExits.EmptyText = ok && _ed.JumpOnlyOption ? "还没有住宅出口，现在是直连。在下面粘贴住宅，点「添加为新出口」" : "还没有住宅出口";
            _lstExits.EndUpdate();

            _lstRoutes.BeginUpdate();
            _lstRoutes.Items.Clear();
            if (ok) foreach (RouteEntry r in _ed.Routes) _lstRoutes.Items.Add(r);
            _lstRoutes.EndUpdate();
            _lbRouteHelp.Text = "AdsPower 等浏览器里直接填了住宅代理的，把那个住宅的地址加在这里，浏览器连它时会先走跳板。";

            if (Pending)
            {
                _lbStatus.Set(Mark.Info, "还没生效，点「保存并生效」：\n• " + string.Join("\n• ", PendingItems()));
                _pendingShown = true;
            }
            else if (!_busy && (_pendingShown || _lbStatus.Text.Length == 0))
            {
                // Only replaces the pending list; the result of a save or switch stays until the next edit.
                _lbStatus.Set(Mark.None, ok ? "没有要保存的改动。" : "");
                _pendingShown = false;
            }
            UpdateButtons();
            // Sections change height here; repaint the whole body so no stale copy of a moved section stays on screen.
            _body.PerformLayout();
            _body.Invalidate(true);
        }

        void UpdateButtons()
        {
            bool ok = !_busy && _ed != null && _ed.Problem == null;
            bool jumps = ok && _ed.Chain && _ed.JumpProblem == null;
            var j = _lstJumps.SelectedItem as JumpEntry;
            var x = _lstExits.SelectedItem as ExitEntry;
            var r = _lstRoutes.SelectedItem as RouteEntry;
            // 用这个 on the one in use takes back a pending switch.
            _btnUseJump.Enabled = jumps && j != null && !j.Dead && (j.InUse ? _switchJumpAfterSave != null : j.Name != _switchJumpAfterSave);
            _btnRemoveJump.Enabled = jumps && j != null && !j.Dead;
            _btnAddJump.Enabled = jumps || (ok && !_ed.Chain);
            _tbJump.Enabled = _btnAddJump.Enabled;
            _rbOnly.Enabled = jumps;
            _rbVia.Enabled = jumps && _ed.Exits.Count > 0;
            _btnUseExit.Enabled = ok && x != null && (x.InUse ? _switchExitAfterSave != null : x.Name != _switchExitAfterSave);
            // The last residential may go when 「只用跳板」 is there to fall back on.
            _btnRemoveExit.Enabled = ok && x != null && (_ed.Exits.Count > 1 || _ed.JumpOnlyOption);
            _btnAddExit.Enabled = ok;
            _btnExit.Enabled = ok && (x != null || _ed.Exits.Count == 1);
            _btnRemoveRoute.Enabled = ok && r != null && !r.IsExit;
            _btnAddRoute.Enabled = ok;
            _btnTestJumps.Enabled = jumps && _testsRunning == 0;
            _btnTestExits.Enabled = ok && _testsRunning == 0 && _ed.Exits.Count > 0;
            _btnTestJumps.Text = _btnTestExits.Text = _testsRunning > 0 ? "测速中…" : "测速";
            _btnSave.Enabled = ok && Pending;
            _btnUndo.Enabled = !_busy && Pending;
            _btnClose.Enabled = !_busy;
        }

        // ------------------------------------------------------------ edits

        void PreviewJump()
        {
            string t = _tbJump.Text.Trim();
            if (t.Length == 0) { SetHint(_hintJump, null, ""); return; }
            try
            {
                JumpNode n = LinkParser.ParseJump(t);
                SetHint(_hintJump, true, n.Summary + (n.Name.Length > 0 ? " · " + n.Name : ""));
            }
            catch (Exception e) { SetHint(_hintJump, false, "认不出来：" + e.Message); }
        }

        void AddJump()
        {
            if (!_btnAddJump.Enabled) return;
            try
            {
                JumpNode n = LinkParser.ParseJump(_tbJump.Text);
                bool toChain = !_ed.Chain;
                string sameServer = null;
                if (toChain) _ed.SwitchToChain(new[] { n });
                else sameServer = _ed.AddJump(n);
                _addedJumps.Add(n.Name);
                _tbJump.Clear();
                SetHint(_hintJump, true, toChain
                    ? "会改成链式代理（跳板「" + n.Name + "」），点「保存并生效」写进配置"
                    : "已加入「" + n.Name + "」" + (sameServer != null ? "（和「" + sameServer + "」同一台服务器、不同账号）" : "") +
                      "，点「保存并生效」写进配置");
            }
            catch (FormatException e) { SetHint(_hintJump, false, "认不出来：" + e.Message); }
            catch (Exception e) { SetHint(_hintJump, false, e.Message); }
            Render();
        }

        void RemoveJump()
        {
            var j = _lstJumps.SelectedItem as JumpEntry;
            if (j == null || !_btnRemoveJump.Enabled) return;
            try
            {
                _ed.RemoveJump(j.Name);
                _addedJumps.Remove(j.Name);
                if (_switchJumpAfterSave == j.Name) _switchJumpAfterSave = null;
                JumpEntry next = _ed.Jumps.FirstOrDefault(x => !x.Dead);
                SetHint(_hintJump, true, "已删除「" + j.Name + "」，点「保存并生效」写进配置" +
                    (j.InUse && next != null && _switchJumpAfterSave == null ? "（保存后改用" + JumpLabel(next.Name) + "）" : ""));
            }
            catch (Exception e) { SetHint(_hintJump, false, e.Message); }
            Render();
        }

        string JumpLabel(string name) { return (_directView ? "节点「" : "跳板「") + name + "」"; }

        /// <summary>
        /// 「用这个」 on a jump: the jump the residentials (and 只用跳板) go through. It waits
        /// for 保存并生效; the one in use takes back a pending switch.
        /// </summary>
        void UseJump()
        {
            var j = _lstJumps.SelectedItem as JumpEntry;
            if (j == null || !_btnUseJump.Enabled) return;
            _switchJumpAfterSave = j.InUse ? null : j.Name;
            SetHint(_hintJump, null, "");
            Render();
        }

        bool ConfirmJumpOnly()
        {
            return Dialog.Show(this,
                "本机 → 节点 → 网站，不连住宅。\n\n" +
                "• 网站看到的是节点服务器的 IP（一般是机房 IP，不是住宅 IP），看重 IP 的网站和账号可能会受影响\n" +
                "• 「跳板节点」会变成「直连节点」，用哪个就在那里选（就是现在标着「正在用」的那个）\n" +
                "• 住宅出口都还在，选「链式代理」再点「保存并生效」就切回去\n\n" +
                "断网保护全程开着，不会漏出真实 IP。",
                "ClashGuard · 切换到直连？", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                "切到直连", "取消") == DialogResult.Yes;
        }

        /// <summary>
        /// The 出口方式 radios pick, for 保存并生效: 只用跳板 the jump group in the exit group
        /// (added to the profile first, the first time); 经过住宅 the residential in use
        /// before, else the one selected in the list, or the first one.
        /// </summary>
        void UseMode(bool jumpOnly, bool confirm)
        {
            if (_busy || _ed == null || _ed.Problem != null || !_ed.Chain || _ed.JumpProblem != null) return;
            if (!jumpOnly)
            {
                if (_rbVia.Checked) return;
                if (_ed.Exits.Count == 0) { SetHint(_hintMode, false, "还没有住宅：先在下面「住宅出口」里加一个"); return; }
                bool liveVia = _liveState == 1 && _ed.Exits.Any(x => x.Name == _liveNow);
                PickExit(liveVia ? _liveNow : (_lstExits.SelectedItem as ExitEntry ?? _ed.Exits[0]).Name);
                return;
            }
            if (_rbOnly.Checked) return;
            if (!_ed.JumpOnlyOption)
            {
                if (confirm && !ConfirmJumpOnly()) return;
                try { _ed.AddJumpOnlyOption(); }
                catch (Exception e) { SetHint(_hintMode, false, e.Message); Render(); return; }
            }
            PickExit(_ed.JumpGroup);
        }

        /// <summary>Picks the exit-group member to use after 保存并生效; the one in use takes back a pending switch.</summary>
        void PickExit(string member)
        {
            _switchExitAfterSave = _liveState == 1 && member == _liveNow ? null : member;
            SetHint(_hintMode, null, "");
            SetHint(_hintExit, null, "");
            Render();
        }

        /// <summary>A share link of a jump (hysteria2:// etc.), not a residential socks5:// address.</summary>
        static bool IsJumpLink(string t)
        {
            int i = (t ?? "").IndexOf("://", StringComparison.Ordinal);
            if (i <= 0) return false;
            string scheme = t.Substring(0, i).Trim().ToLowerInvariant();
            return scheme != "socks5" && scheme != "socks" && scheme != "socks5h";
        }

        void PreviewExit()
        {
            string t = _tbExit.Text.Trim();
            if (t.Length == 0) { SetHint(_hintExit, null, ""); return; }
            if (IsJumpLink(t)) { SetHint(_hintExit, false, JumpLinkHere); return; }
            try { SetHint(_hintExit, true, LinkParser.ParseResidential(t).Summary); }
            catch (Exception e) { SetHint(_hintExit, false, "认不出来：" + e.Message); }
        }

        const string JumpLinkHere = "这是跳板链接，请粘贴到上面「跳板节点」的框里";

        /// <summary>The exit to replace: the selected one, or the only one.</summary>
        ExitEntry TargetExit()
        {
            var x = _lstExits.SelectedItem as ExitEntry;
            if (x == null && _ed != null && _ed.Exits.Count == 1) x = _ed.Exits[0];
            return x;
        }

        void ReplaceExit()
        {
            if (!_btnExit.Enabled) return;
            ExitEntry x = TargetExit();
            if (x == null) { SetHint(_hintExit, false, "先在上面的列表里选中要更换的住宅出口"); return; }
            if (IsJumpLink(_tbExit.Text.Trim())) { SetHint(_hintExit, false, JumpLinkHere); return; }
            try
            {
                Residential r = LinkParser.ParseResidential(_tbExit.Text);
                _ed.ReplaceExit(x.Name, r);
                _tbExit.Clear();
                SetHint(_hintExit, true, (_ed.Exits.Count > 1 ? "「" + x.Name + "」" : "住宅出口") + "会换成 " + r.Host + ":" + r.Port +
                    "，点「保存并生效」写进配置");
            }
            catch (FormatException e) { SetHint(_hintExit, false, "认不出来：" + e.Message); }
            catch (Exception e) { SetHint(_hintExit, false, e.Message); }
            Render();
        }

        void AddExit()
        {
            if (!_btnAddExit.Enabled) return;
            if (IsJumpLink(_tbExit.Text.Trim())) { SetHint(_hintExit, false, JumpLinkHere); return; }
            try
            {
                Residential r = LinkParser.ParseResidential(_tbExit.Text);
                bool first = _ed.Exits.Count == 0;
                string name = _ed.AddExit(r);
                _addedExits.Add(name);
                _tbExit.Clear();
                // The first residential of a 「只用跳板」 deploy is what it was added for: use it
                // after the save (picking 「只用跳板」 again takes that back).
                if (first) _switchExitAfterSave = name;
                SetHint(_hintExit, true, "已加入「" + name + "」，点「保存并生效」写进配置" +
                    (first ? "，保存后改成链式代理（本机 → 跳板 → 住宅 → 网站）" : ""));
            }
            catch (FormatException e) { SetHint(_hintExit, false, "认不出来：" + e.Message); }
            catch (Exception e) { SetHint(_hintExit, false, e.Message); }
            Render();
        }

        void RemoveExit()
        {
            var x = _lstExits.SelectedItem as ExitEntry;
            if (x == null || !_btnRemoveExit.Enabled) return;
            try
            {
                bool inUse = x.InUse;
                _ed.RemoveExit(x.Name);
                _addedExits.Remove(x.Name);
                if (_switchExitAfterSave == x.Name) _switchExitAfterSave = null;
                SetHint(_hintExit, true, "已删除「" + x.Name + "」，点「保存并生效」写进配置" +
                    (!inUse ? "" : _ed.Exits.Count > 0 ? "（保存后改用「" + _ed.Exits[0].Name + "」）" : "（保存后改成直连）"));
            }
            catch (Exception e) { SetHint(_hintExit, false, e.Message); }
            Render();
        }

        /// <summary>「用这个」 on a residential: use it (经过住宅, also when 只用跳板 was on) after 保存并生效.</summary>
        void UseExit()
        {
            var x = _lstExits.SelectedItem as ExitEntry;
            if (x == null || !_btnUseExit.Enabled) return;
            PickExit(x.Name);
        }

        /// <summary>
        /// 保存并生效 with only a jump or exit picked: selects them in the running core (like
        /// clicking them in Clash Verge's 代理 page; the profile file does not change), closes
        /// the connections still on the old path, makes sure Clash Verge will not put the old
        /// ones back when it starts, and reports the new exit IP.
        /// </summary>
        void ApplySwitches()
        {
            if (_liveState == 0) { Status("正在读取当前线路，请稍候再点「保存并生效」。"); return; }
            if (_liveState != 1 || _liveExits == null) { Status("无法连接 Clash 内核，暂时无法切换线路。请确认 Clash Verge 已启动后再试。", false); QueryLive(); return; }
            string jumpGroup = _ed.JumpGroup, exitGroup = _ed.ExitGroup;
            string jump = _switchJumpAfterSave, exit = _switchExitAfterSave;
            const string reload = "还没加载进 Clash：Clash Verge 可能还在用旧配置，重启它再试";
            if (jump != null && (_liveJumps == null || !_liveJumps.Contains(jump))) { Status(JumpLabel(jump) + reload, false); return; }
            if (exit != null && !_liveExits.Contains(exit)) { Status(ExitLabel(exit) + reload, false); return; }

            var picks = new List<KeyValuePair<string, string>>();
            if (jump != null) picks.Add(new KeyValuePair<string, string>(jumpGroup, jump));
            if (exit != null) picks.Add(new KeyValuePair<string, string>(exitGroup, exit));
            List<string> residentials = _ed.Exits.Select(x => x.Name).ToList();
            string exitAfter = exit ?? _liveNow;
            string done = (exitAfter != null ? "已切换：" + Route(exitAfter, jump ?? _liveJumpNow) : "已切到" + JumpLabel(jump)) + "\n";
            string unreachable = "海外出口没测通：" +
                (jump != null || IsJumpOnly(exitAfter) ? "这个跳板可能连不上" : "这个住宅可能连不上（账号密码不对或过期）") +
                "，换回原来的线路试试。断网保护开着，不会漏出真实 IP。";

            if (_app != null) _app.ExpectExitChange(); // a switch here is no surprise: no IP-change alert
            SetBusy(true);
            Status("正在切换…");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<string> all;
                // A new jump moves every residential and 只用跳板; a new exit moves what went through the old one.
                var closeVia = new List<string>();
                int switched = 0;
                foreach (var p in picks)
                {
                    string old = Verge.GroupNow(p.Key, out all);
                    string err = Verge.Select(p.Key, p.Value);
                    if (err != null)
                    {
                        string head = switched > 0 ? "没有切换完：" : "没有切换：";
                        OnUi(() => { SetBusy(false); Status(head + err, false); QueryLive(); });
                        return;
                    }
                    switched++;
                    App.Log("nodes: " + (p.Key == exitGroup ? "exit" : "jump") + " switched");
                    if (old == null || old == p.Value) continue;
                    if (p.Key == jumpGroup) { closeVia.AddRange(residentials); closeVia.Add(jumpGroup); }
                    else closeVia.Add(old);
                }
                int closed = closeVia.Count > 0 ? Math.Max(0, Verge.CloseConnectionsVia(closeVia.Distinct().ToList())) : 0;

                // Clash Verge selects the node it recorded for each group again whenever it
                // starts; when that record disagrees, drop it (Clash Verge stopped meanwhile).
                string note = "";
                var stale = new List<KeyValuePair<string, string>>();
                foreach (var p in picks)
                {
                    bool unknown;
                    string rec = Verge.RecordedSelection(p.Key, out unknown);
                    if (unknown) note = "\n注意：Clash Verge 的 profiles.yaml 格式认不出来，" + Redo(picks);
                    else if (rec != null && rec != p.Value) stale.Add(p);
                }
                if (stale.Count > 0)
                {
                    OnUi(() => Status("已切换。Clash Verge 仍记录着原来的选择，正在清除（会重启 Clash Verge，断网保护不受影响）…"));
                    int forgot = 0;
                    string rerr = Verge.Restart(() => { foreach (var p in stale) if (Verge.ForgetRecordedSelection(p.Key)) forgot++; }, m => OnUi(() => Status(m)));
                    if (rerr != null) note = "\n" + rerr;
                    else if (forgot < stale.Count) note = "\n注意：未能修改 Clash Verge 的记录，" + Redo(stale);
                    // The core may have restarted with Clash Verge: wait for it and make sure the choices held.
                    var sw = Stopwatch.StartNew();
                    string now2 = null;
                    while (now2 == null && sw.Elapsed.TotalSeconds < 45)
                    {
                        Thread.Sleep(3000);
                        now2 = Verge.GroupNow(picks[0].Key, out all);
                    }
                    foreach (var p in picks)
                    {
                        string n = Verge.GroupNow(p.Key, out all);
                        if (n != null && n != p.Value) Verge.Select(p.Key, p.Value);
                    }
                }

                ExitState xs = null;
                try { xs = Probe.Exits(); } catch { }
                bool good = xs != null && xs.Overseas != null && xs.Overseas.Ok && !Probe.IsLeak(xs);
                string ip = xs != null && xs.Overseas != null && xs.Overseas.Ok
                    ? "海外出口：" + xs.Overseas.Country + " " + xs.Overseas.Ip + (Probe.IsLeak(xs) ? "  ✗ 看起来是国内 IP，请检查！" : "")
                    : unreachable;
                string msg = done + ip +
                    (closed > 0 ? "\n旧连接已断开，刷新网页即可使用新线路。" : "") + note;
                OnUi(() =>
                {
                    _switchJumpAfterSave = _switchExitAfterSave = null;
                    SetBusy(false);
                    Status(msg, good);
                    QueryLive();
                    Render();
                    if (_app != null) { _app.ExpectExitChange(); _app.RefreshNow(); }
                });
            });
        }

        static string Redo(IEnumerable<KeyValuePair<string, string>> picks)
        {
            return "Clash Verge 重启后可能换回原来那个；到时在它的「代理」页把" +
                string.Join("、", picks.Select(p => "「" + p.Key + "」选成「" + p.Value + "」")) + "。";
        }

        void PreviewRoute()
        {
            string t = _tbRoute.Text.Trim();
            if (t.Length == 0) { SetHint(_hintRoute, null, ""); return; }
            try { SetHint(_hintRoute, true, "地址 " + ProfileEditor.RouteHost(t)); }
            catch (Exception e) { SetHint(_hintRoute, false, e.Message); }
        }

        void AddRoute()
        {
            if (!_btnAddRoute.Enabled) return;
            try
            {
                string host = _ed.AddRoute(_tbRoute.Text);
                _tbRoute.Clear();
                SetHint(_hintRoute, true, "已加入 " + host + "，点「保存并生效」写进配置");
            }
            catch (Exception e) { SetHint(_hintRoute, false, e.Message); }
            Render();
        }

        void RemoveRoute()
        {
            var r = _lstRoutes.SelectedItem as RouteEntry;
            if (r == null) return;
            try
            {
                _ed.RemoveRoute(r.Host);
                SetHint(_hintRoute, true, "已删除 " + r.Host + "，点「保存并生效」写进配置");
            }
            catch (Exception e) { SetHint(_hintRoute, false, e.Message); }
            Render();
        }

        void Undo()
        {
            Reload();
            _lbStatus.Set(Mark.None, "改动已撤销，重新读取了配置文件。");
        }

        // ------------------------------------------------------------ save

        void Status(string text, bool? ok = null)
        {
            _pendingShown = false;
            // null: still working (a result is true or false)
            _lbStatus.Set(ok == true ? Mark.Ok : ok == false ? Mark.Fail : Mark.Wait, text);
        }

        /// <summary>
        /// Runs <paramref name="a"/> on the UI thread. The core answers in a few milliseconds, often
        /// before the window handle exists (the form is built, then hosted and shown): BeginInvoke
        /// throws then, so such actions wait in a queue until the handle is created.
        /// </summary>
        void OnUi(Action a)
        {
            lock (_uiQueue)
            {
                if (!_uiReady) { _uiQueue.Add(a); return; }
            }
            try { if (!IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            List<Action> queued;
            lock (_uiQueue)
            {
                _uiReady = true;
                queued = new List<Action>(_uiQueue);
                _uiQueue.Clear();
            }
            foreach (Action a in queued)
                try { BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _liveRetry.Stop();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _liveRetry.Dispose();
            base.Dispose(disposing);
        }

        void SetBusy(bool busy)
        {
            _busy = busy;
            _body.Enabled = !busy && _ed != null && _ed.Problem == null;
            UpdateButtons();
        }

        void Save()
        {
            if (!Pending || _busy) return;
            if (_preview)
            {
                Dialog.Show(this, "预览模式不写入。改动：\n• " + string.Join("\n• ", PendingItems()), "ClashGuard");
                return;
            }
            // Only a jump or exit picked: the profile stays as it is.
            if (!_ed.Dirty) { ApplySwitches(); return; }
            if (_ed.ChangedOnDisk())
            {
                Dialog.Show(this,
                    "配置文件刚刚被其他程序修改过（例如在 Clash Verge 中编辑过）。\n为避免覆盖这些修改，本次没有保存。\n\n请点击「撤销改动」重新读取配置，然后再修改一次。",
                    "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (_app != null) _app.ExpectExitChange();
            SetBusy(true);
            Status("正在用 Clash Verge 的内核校验新配置…");
            byte[] next = _ed.ToBytes(), prev = _ed.OriginalBytes;
            List<string> needles = _ed.Needles();
            List<string> added = new List<string>(_addedJumps);
            List<string> addedExits = new List<string>(_addedExits);
            List<string> expectMembers = _ed.Chain ? _ed.Jumps.Select(j => j.Name).ToList() : null;
            string exitGroup = _ed.ExitGroup;
            // Every member of the exit group (the residentials, and the jump group for 只用跳板).
            List<string> exits = new List<string>(_ed.ExitMembers);
            List<string> residentials = _ed.Exits.Select(x => x.Name).ToList();
            string jumpGroup = _ed.Chain && _ed.JumpProblem == null ? _ed.JumpGroup : null;
            string switchJump = jumpGroup != null && _ed.Jumps.Any(j => j.Name == _switchJumpAfterSave && !j.Dead) ? _switchJumpAfterSave : null;
            string switchExit = _switchExitAfterSave != null && exits.Contains(_switchExitAfterSave) ? _switchExitAfterSave : null;
            string switchExitLabel = switchExit != null ? ExitLabel(switchExit) : null;
            bool switchExitIsJump = switchExit != null && switchExit == jumpGroup;
            var expect = new Dictionary<string, List<string>> { { exitGroup, exits } };
            if (expectMembers != null) expect[_ed.JumpGroup] = expectMembers;
            bool exitChanged = _ed.Changes.Any(c => c.StartsWith("住宅出口", StringComparison.Ordinal));
            string summary = string.Join("\n• ", _ed.Changes);
            int changeCount = _ed.Changes.Count;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<string> tmp;
                string prevNow = Verge.GroupNow(exitGroup, out tmp);
                string prevJump = jumpGroup != null ? Verge.GroupNow(jumpGroup, out tmp) : null;

                // 1. Validate a copy with the core; nothing on disk changes if it fails.
                string pending = Path.Combine(Paths.DataDir, "nodes-pending.yaml");
                string err = null, skipped = null;
                try
                {
                    File.WriteAllBytes(pending, next);
                    err = CoreCheck.Validate(pending);
                }
                catch (Exception e) { skipped = e.Message; }
                finally { try { File.Delete(pending); } catch { } }
                if (err != null)
                {
                    OnUi(() => { SetBusy(false); Render(); Status("内核校验没通过，配置没有写入，什么都没变：\n" + err, false); });
                    return;
                }

                // 2. Back up, write, restart Clash Verge.
                string backup = _path + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                DateTime t0 = DateTime.Now;
                try
                {
                    File.Copy(_path, backup, true);
                    File.WriteAllBytes(_path, next);
                }
                catch (Exception e)
                {
                    OnUi(() => { SetBusy(false); Render(); Status("写入配置失败（没有改动）：" + e.Message, false); });
                    return;
                }
                App.Log("nodes: profile written (" + changeCount + " changes), restarting Clash Verge");
                OnUi(() => Status((skipped != null ? "（没做内核校验：" + skipped + "）\n" : "内核校验通过，已写入。") + "正在重启 Clash Verge 加载新配置…"));
                // A queued switch: drop Clash Verge's record of that group while it is stopped,
                // when it names another member (it would put that one back on every start).
                Action whileStopped = null;
                if (switchJump != null || switchExit != null)
                    whileStopped = () =>
                    {
                        foreach (var g in new[] { new[] { jumpGroup, switchJump }, new[] { exitGroup, switchExit } })
                        {
                            if (g[1] == null) continue;
                            try
                            {
                                bool unknown;
                                string rec = Verge.RecordedSelection(g[0], out unknown);
                                if (rec != null && rec != g[1]) Verge.ForgetRecordedSelection(g[0]);
                            }
                            catch (Exception e) { App.Log("forget selection: " + e.Message); }
                        }
                    };
                string restartErr = Verge.Restart(whileStopped, m => OnUi(() => Status(m)));
                if (restartErr != null)
                {
                    OnUi(() => Done(false, "配置已写入（旧配置备份在 " + Path.GetFileName(backup) + "），但是：" + restartErr));
                    return;
                }

                // 3. Wait until the regenerated runtime config has the new nodes and the internet works.
                OnUi(() => Status("Clash Verge 已重启，正在等它加载新配置并测试外网（最多 " + WaitSeconds + " 秒）…"));
                Outcome o = WaitLive(t0, needles, expect);
                if (!o.Loaded || !o.Egress)
                {
                    OnUi(() => OfferRollback(o, prev, backup));
                    return;
                }

                // 4. Report: latency of each new jump, and the exit IP when the exit changed.
                var sb = new StringBuilder("已生效（Clash Verge 已加载新配置，外网正常）：\n• " + summary);
                foreach (string name in added)
                {
                    if (expectMembers == null || !expectMembers.Contains(name)) continue;
                    string why;
                    int? ms = Verge.Delay(name, out why);
                    sb.Append("\n跳板「" + name + "」" + (ms.HasValue ? "延迟 " + ms.Value + " ms ✓" : "测速没通过：" + why + "（链接可能有误，或者节点没开）"));
                }
                foreach (string name in addedExits)
                {
                    if (!exits.Contains(name)) continue;
                    string why;
                    int? ms = Verge.Delay(name, out why);
                    sb.Append("\n住宅出口「" + name + "」" + (ms.HasValue
                        ? "延迟 " + ms.Value + " ms ✓"
                        : "测速没通过：" + why + "（账号密码可能不对、住宅已过期，或不支持经跳板连）"));
                }
                // The queued jump switch; otherwise keep the jump in use.
                bool switched = false;
                if (switchJump != null)
                {
                    string serr = Verge.Select(jumpGroup, switchJump);
                    if (serr != null) sb.Append("\n未能切换到" + JumpLabel(switchJump) + "：" + serr);
                    else
                    {
                        App.Log("nodes: jump switched after save");
                        Verge.CloseConnectionsVia(new List<string>(residentials) { jumpGroup });
                        sb.Append("\n已切到" + JumpLabel(switchJump));
                        switched = exitChanged = true;
                    }
                }
                else if (prevJump != null)
                {
                    string nowJump = Verge.GroupNow(jumpGroup, out tmp);
                    if (nowJump != null && nowJump != prevJump && tmp.Contains(prevJump)) Verge.Select(jumpGroup, prevJump);
                }
                // The queued exit switch; otherwise keep the exit in use. If that was deleted,
                // the core falls back to the first one: say so.
                if (switchExit != null)
                {
                    string serr = Verge.Select(exitGroup, switchExit);
                    if (serr != null) sb.Append("\n未能切换到" + switchExitLabel + "：" + serr);
                    else
                    {
                        App.Log("nodes: exit switched after save");
                        if (prevNow != null && prevNow != switchExit) Verge.CloseConnectionsVia(prevNow);
                        sb.Append("\n已切到" + switchExitLabel);
                        switched = exitChanged = true;
                    }
                }
                else
                {
                    string nowAfter = Verge.GroupNow(exitGroup, out tmp);
                    if (prevNow != null && nowAfter != null && nowAfter != prevNow)
                    {
                        if (exits.Contains(prevNow)) Verge.Select(exitGroup, prevNow);
                        else
                        {
                            sb.Append("\n删掉的是正在用的出口，现在用的是「" + nowAfter + "」");
                            exitChanged = true;
                        }
                    }
                }
                bool good = true;
                if (exitChanged)
                {
                    try
                    {
                        ExitState x = Probe.Exits();
                        bool seen = x.Overseas != null && x.Overseas.Ok;
                        sb.Append(seen
                            ? "\n海外出口：" + x.Overseas.Country + " " + x.Overseas.Ip + (Probe.IsLeak(x) ? "  ✗ 看起来是国内 IP，请检查！" : "")
                            : switched && switchExitIsJump
                            ? "\n海外出口没测通：这个跳板可能连不上，换回原来的线路试试。断网保护开着，不会漏出真实 IP。"
                            : "\n海外出口暂时没测出来，托盘图标稍后会更新。");
                        if (switched && (!seen || Probe.IsLeak(x))) good = false;
                    }
                    catch { }
                }
                string report = sb.ToString();
                OnUi(() => Done(good, report));
            });
        }

        sealed class Outcome
        {
            public bool Loaded, Egress;
            public string Detail = "";
        }

        static Outcome WaitLive(DateTime since, List<string> needles, Dictionary<string, List<string>> expect)
        {
            var o = new Outcome();
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < WaitSeconds)
            {
                Thread.Sleep(3000);
                if (!o.Loaded)
                {
                    o.Loaded = Verge.RuntimeHas(since, needles);
                    if (o.Loaded && expect != null)
                    {
                        // Best effort: when the API answers, the running core must list exactly these members.
                        foreach (var g in expect)
                        {
                            List<string> live = Verge.GroupMembers(g.Key);
                            if (live != null && !live.SequenceEqual(g.Value)) o.Loaded = false;
                        }
                    }
                    if (!o.Loaded) continue;
                }
                CoreCheck.Readiness r = CoreCheck.Ready();
                o.Egress = r.Service && r.Tun && r.Egress;
                o.Detail = !r.Service ? "Clash Verge 服务没在运行" : !r.Tun ? "虚拟网卡（TUN）没连上" : r.EgressDetail;
                if (o.Egress) break;
            }
            return o;
        }

        void OfferRollback(Outcome o, byte[] prev, string backup)
        {
            string what = !o.Loaded
                ? "Clash Verge 在 " + WaitSeconds + " 秒内没有加载新配置。"
                : "新配置已加载，但 " + WaitSeconds + " 秒内外网一直不通（" + o.Detail + "）。";
            DialogResult r = Dialog.Show(this,
                what + "\n断网保护始终开启，不会泄漏真实 IP，但目前海外网站可能无法访问。\n\n是否恢复为修改前的配置？（推荐）",
                "ClashGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1,
                "恢复修改前的配置", "保留现在的");
            if (r != DialogResult.Yes)
            {
                Done(false, what + "\n保留了新配置。修改前的配置备份在 " + Path.GetFileName(backup) + "。");
                return;
            }
            Status("正在恢复修改前的配置并重启 Clash Verge…");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string msg;
                try
                {
                    File.WriteAllBytes(_path, prev);
                    App.Log("nodes: rolled back");
                    DateTime t0 = DateTime.Now;
                    string err = Verge.Restart(null, m => OnUi(() => Status(m)));
                    if (err != null) msg = "已经把配置恢复成修改前的样子，但是：" + err;
                    else
                    {
                        Outcome back = WaitLive(t0, new List<string>(), null);
                        msg = back.Egress ? "已恢复成修改前的配置，外网正常。刚才的改动没有保留。"
                                          : "已恢复成修改前的配置，但外网还是不通（" + back.Detail + "）。点托盘「断网了怎么办？」看排查步骤。";
                    }
                }
                catch (Exception e) { msg = "恢复失败：" + e.Message + "。备份在 " + backup; }
                OnUi(() => Done(false, msg));
            });
        }

        void Done(bool ok, string message)
        {
            Reload();
            SetBusy(false);
            Status(message, ok);
            if (_app != null) { _app.ExpectExitChange(); _app.RefreshNow(); }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ActiveControl = null; // no focus ring on the first card until the keyboard is used
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_busy && e.CloseReason == CloseReason.UserClosing)
            {
                Dialog.Show(this, "正在保存和检查，等它结束再关。", "ClashGuard");
                e.Cancel = true;
                return;
            }
            if (Pending && !_preview && e.CloseReason == CloseReason.UserClosing)
            {
                DialogResult r = Dialog.Show(this, "这些改动还没生效：\n• " + string.Join("\n• ", PendingItems()),
                    "ClashGuard · 不保存就关闭吗？", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2,
                    "不保存，关闭", "返回");
                if (r != DialogResult.Yes) { e.Cancel = true; return; }
            }
            base.OnFormClosing(e);
        }

        // ------------------------------------------------------------ preview

        /// <summary>
        /// The scrolling body. Scrolling (wheel or bar) moves child windows by copying
        /// pixels, and a section that moved while the body re-laid out could leave a
        /// stale copy behind; repaint everything after a scroll.
        /// </summary>
        sealed class RepaintingFlowPanel : FlowLayoutPanel
        {
            public RepaintingFlowPanel() { DoubleBuffered = true; ResizeRedraw = true; Theme.DarkScroll(this); }

            protected override void OnScroll(ScrollEventArgs se)
            {
                base.OnScroll(se);
                Invalidate(true);
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                Invalidate(true);
            }
        }

        void SelectExit(string name)
        {
            for (int i = 0; i < _lstExits.Items.Count; i++)
                if (((ExitEntry)_lstExits.Items[i]).Name == name) _lstExits.SelectedIndex = i;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        readonly List<string> _wheelReport = new List<string>();

        /// <summary>ClashGuard.exe --preview-nodes &lt;profile&gt; [png]: no tray, never writes.</summary>
        public static NodesForm Preview(string profile) { return new NodesForm(null, profile); }

        /// <summary>Applies edit ops (same syntax as --edit-profile) in memory, for screenshots.</summary>
        public void PreviewEdits(IEnumerable<string> ops)
        {
            foreach (string op in ops)
            {
                int eq = op.IndexOf('=');
                if (eq < 0) continue;
                string k = op.Substring(0, eq).Trim(), v = op.Substring(eq + 1).Trim();
                if (k == "add-jump" || k == "to-chain") { _tbJump.Text = v; AddJump(); }
                else if (k == "to-direct") { _ed.SwitchToDirect(); SetHint(_hintJump, true, "会改成只用住宅，点「保存并生效」写进配置"); Render(); }
                else if (k == "jump-now")
                {
                    // Pretend the core uses this jump-group member (screenshots only).
                    _liveJumpNow = v;
                    _liveJumps = _ed.Jumps.Select(j => j.Name).ToList();
                    if (_liveState != 1) { _liveNow = _ed.ExitName ?? _ed.JumpGroup; _liveExits = new List<string>(_ed.ExitMembers); _liveState = 1; }
                    Render();
                }
                else if (k == "use-jump")
                {
                    for (int i = 0; i < _lstJumps.Items.Count; i++)
                        if (((JumpEntry)_lstJumps.Items[i]).Name == v) _lstJumps.SelectedIndex = i;
                    UseJump();
                }
                else if (k == "use-exit") { SelectExit(v); UseExit(); }
                else if (k == "mode") UseMode(v == "only", false);
                else if (k == "select-jump")
                {
                    for (int i = 0; i < _lstJumps.Items.Count; i++)
                        if (((JumpEntry)_lstJumps.Items[i]).Name == v) _lstJumps.SelectedIndex = i;
                }
                else if (k == "exit") { _tbExit.Text = v; ReplaceExit(); }
                else if (k == "add-exit") { _tbExit.Text = v; AddExit(); }
                else if (k == "select-exit") { SelectExit(v); }
                else if (k == "remove-exit") { SelectExit(v); RemoveExit(); }
                else if (k == "now")
                {
                    // Pretend the core uses this residential (screenshots only).
                    _liveNow = v;
                    _liveExits = new List<string>(_ed.ExitMembers);
                    _liveState = 1;
                    Render();
                }
                else if (k == "wheel")
                {
                    // Turn the wheel 3 notches down over a control and note whether the page
                    // scrolled (checks that no control keeps the wheel; previews only).
                    Control c = v == "jumps" ? _lstJumps : v == "exits" ? _lstExits : v == "routes" ? _lstRoutes :
                                v == "input" ? _tbJump : v == "mode" ? (Control)_rbVia : v == "card" ? _lbJumpAdd : null;
                    if (c == null) continue;
                    int before = _body.VerticalScroll.Value;
                    Point at = c.PointToScreen(new Point(c.Width / 2, Math.Min(c.Height / 2, Ui.Px(20))));
                    SendMessage(c.Handle, 0x020A, (IntPtr)((-120 * 3) << 16), (IntPtr)((at.Y << 16) | (at.X & 0xFFFF)));
                    Application.DoEvents();
                    _wheelReport.Add(v + " " + before + "->" + _body.VerticalScroll.Value);
                    _body.AutoScrollPosition = new Point(0, 0);
                    Application.DoEvents();
                }
                else if (k == "wheel-report") File.WriteAllLines(v, _wheelReport);
                else if (k == "delay")
                {
                    // Pretend a 测速 result, "name:123" or "name:fail" (screenshots only).
                    int c = v.LastIndexOf(':');
                    if (c <= 0) continue;
                    string name = v.Substring(0, c), r = v.Substring(c + 1);
                    int ms;
                    _delays[name] = int.TryParse(r, out ms)
                        ? new DelayResult { Mark = ms < 500 ? Mark.Ok : Mark.Warn, Text = ms + " ms" }
                        : new DelayResult { Mark = Mark.Fail, Text = "不通", Tip = "测速没通过：" + r };
                    _lstJumps.Invalidate();
                    _lstExits.Invalidate();
                }
                else if (k == "add-route") { _tbRoute.Text = v; AddRoute(); }
                else if (k == "type-jump") _tbJump.Text = v;
            }
        }
    }
}
