using System;
using System.Drawing;
using System.IO;
using System.Net.NetworkInformation;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Timer = System.Windows.Forms.Timer;

namespace ClashGuard
{
    /// <summary>
    /// Tray icon + menu. Polls local state every 10 s and the exit IPs every 60 s,
    /// all off the UI thread, and never needs admin rights itself.
    /// </summary>
    sealed class TrayApp : ApplicationContext
    {
        const int LocalIntervalMs = 10 * 1000;
        const int ExitIntervalSec = 60;
        const int SlowIntervalSec = 5 * 60; // STUN and claude.ai; also on 立即检查 and every confirming re-check

        readonly Control _ui; // marshals background results onto the UI thread
        readonly NotifyIcon _tray;
        readonly ContextMenuStrip _menu;
        readonly ToolStripMenuItem _miHeadline, _miToggle, _miRestore, _miAcceptance, _miAutostart, _miIpAlert, _miUpdate;
        readonly Timer _timer;
        readonly EventWaitHandle _showSignal;
        RegisteredWaitHandle _showWait;
        StatusForm _form;
        RunnerForm _runner;

        LocalState _local;
        ExitState _exits;
        Verdict _verdict = new Verdict { State = Overall.Checking, Severity = Severity.Neutral, Headline = "正在检查…" };
        int _overseasFailStreak;
        DateTime _lastExitCheck = DateTime.MinValue, _lastSlowCheck = DateTime.MinValue;
        int _localBusy, _exitBusy;
        Overall? _notified;

        public TrayApp(EventWaitHandle showSignal, bool firstRun)
        {
            _ui = new Control();
            _ui.CreateControl();
            IntPtr unused = _ui.Handle;

            // Right-click menu: what people do often on top, the rest under 更多.
            _menu = new ContextMenuStrip();
            MenuRenderer.Apply(_menu);
            _miHeadline = Item("正在检查…", '\0', ShowStatus);
            _miHeadline.Font = Theme.Strong;
            _menu.Items.Add(_miHeadline);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(Item("打开主界面", Theme.GlyphHome, ShowStatus));
            _menu.Items.Add(Item("管理节点（换住宅 / 加跳板）…", Theme.GlyphSwitch, ShowNodes));
            _menu.Items.Add(Item("立即检查", Theme.GlyphRefresh, RefreshNow));
            _miUpdate = Item("更新", Theme.GlyphDownload, () => StartUpdate(null));
            _miUpdate.Visible = false; // once a newer release is found
            _menu.Items.Add(_miUpdate);
            _menu.Items.Add(new ToolStripSeparator());
            _miToggle = Item("关闭断网保护（临时）", Theme.GlyphPower, () => ToggleProtection(null));
            _menu.Items.Add(_miToggle);
            _miAcceptance = Item("运行验收 1-8、12", Theme.GlyphTasks, () => RunAcceptance(null));
            _menu.Items.Add(_miAcceptance);
            _menu.Items.Add(new ToolStripSeparator());
            var sub = Item("更多", Theme.GlyphMore, null);
            sub.DropDown.Renderer = new MenuRenderer();
            sub.DropDown.BackColor = Theme.Surface;
            sub.DropDownItems.Add(Item("部署向导（第一次用 / 重新部署）…", Theme.GlyphSettings, ShowWizard));
            sub.DropDownItems.Add(Item("导出诊断包", Theme.GlyphPackage, () => ExportDiagnostics(null)));
            sub.DropDownItems.Add(Item("打开 Clash Verge", Theme.GlyphOpen, OpenClashVerge));
            _miRestore = Item("恢复到部署前…", Theme.GlyphUndo, () => ConfirmRestore(null));
            sub.DropDownItems.Add(_miRestore);
            sub.DropDownItems.Add(new ToolStripSeparator());
            _miAutostart = Item("开机自动启动", '\0', ToggleAutostart);
            sub.DropDownItems.Add(_miAutostart);
            _miIpAlert = Item("海外出口 IP 变了就提醒", '\0', ToggleIpAlert);
            sub.DropDownItems.Add(_miIpAlert);
            sub.DropDownItems.Add(Item("在桌面创建「恢复网络」快捷方式", Theme.GlyphLink, () => CreateShortcut(true)));
            sub.DropDownItems.Add(Item("检查更新", Theme.GlyphRefresh, () => CheckForUpdate(true, null)));
            sub.DropDownItems.Add(Item("关于 ClashGuard " + App.Version, Theme.GlyphInfo, () => Shell.Open(Paths.RepoUrl)));
            _menu.Items.Add(sub);
            _menu.Items.Add(Item("断网了怎么办？", Theme.GlyphHelp, () => ShowOfflineHelp(null)));
            _menu.Items.Add(Item("退出 ClashGuard", Theme.GlyphCancel, ExitThread));
            foreach (ToolStripItem it in _menu.Items) MenuRenderer.Item(it);
            _menu.Opening += (s, e) => UpdateMenu();

            _tray = new NotifyIcon
            {
                Icon = IconFor(_verdict, SystemInformation.SmallIconSize.Width),
                Text = "ClashGuard",
                ContextMenuStrip = _menu,
                Visible = true,
            };
            _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowStatus(); };
            _tray.BalloonTipClicked += (s, e) => ShowStatus();

            _timer = new Timer { Interval = LocalIntervalMs };
            _timer.Tick += (s, e) => Tick(false);
            _timer.Start();

            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.TimeChanged += OnTimeChanged;

            _showSignal = showSignal;
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal,
                (o, timedOut) => Post(ShowStatus), null, Timeout.Infinite, false);

            Shell.RefreshAutostartPath();
            if (firstRun) FirstRun();
            // Not deployed yet (a fresh machine, or the wizard was left before 开启保护): every
            // start opens the main window on the wizard's welcome page until it is done; it
            // picks up where the earlier run stopped once the profile is written. Not after
            // 恢复到部署前: undoing it was a choice, and 开始部署 stays in the main window.
            if (!File.Exists(Paths.OffScript) && !File.Exists(Paths.RestoreLog))
            {
                App.Log("not deployed: opening the deploy wizard");
                Post(ShowWizard);
            }
            History.Mark("start");
            SystemEvents.SessionEnding += OnSessionEnding;
            Tick(true);
            StartUpdateChecks();
            ThreadPool.QueueUserWorkItem(_ => Shell.RepairShortcuts());
            ShowOnTaskbar(0);
        }

        /// <summary>
        /// Windows 11 hides a new tray icon (see <see cref="Shell.PromoteTrayIcon"/>). Explorer
        /// writes the icon's settings key a moment after it first shows, so look a few times.
        /// </summary>
        void ShowOnTaskbar(int attempt)
        {
            int[] delays = { 3000, 15000, 60000 };
            if (attempt >= delays.Length) return;
            var t = new Timer { Interval = delays[attempt] };
            t.Tick += (s, e) =>
            {
                t.Stop();
                t.Dispose();
                if (Shell.PromoteTrayIcon()) return;
                ShowOnTaskbar(attempt + 1);
            };
            t.Start();
        }

        /// <summary>
        /// The main window was closed: ClashGuard keeps running in the tray. Say so once, so
        /// closing the window is not taken for quitting.
        /// </summary>
        public void WindowClosed()
        {
            try
            {
                string flag = Path.Combine(Paths.DataDir, "tray-tip.done");
                if (File.Exists(flag)) return;
                File.WriteAllText(flag, DateTime.Now.ToString("s"));
            }
            catch { return; }
            _tray.ShowBalloonTip(8000, "ClashGuard 还在后台保护你",
                "窗口关了，断网保护和检查照常进行。单击右下角的盾牌图标打开窗口；右键它 →「退出 ClashGuard」才会退出。", ToolTipIcon.Info);
        }

        void FirstRun()
        {
            try { Shell.SetAutostart(true); } catch (Exception e) { App.Log("autostart: " + e.Message); }
            if (File.Exists(Paths.OffScript) && !File.Exists(Shell.EmergencyShortcutPath)) CreateShortcut(false);
            _tray.ShowBalloonTip(8000, "ClashGuard 已在右下角运行",
                "盾牌颜色就是状态：绿=保护中，橙=需要注意，红=有问题。单击看详情，右键看菜单。", ToolTipIcon.Info);
        }

        void Post(Action a)
        {
            try { if (!_ui.IsDisposed) _ui.BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        void OnNetworkChanged(object sender, EventArgs e)
        {
            // TUN up/down shows up here; re-check soon, including exits.
            Post(() => CheckSoon(3000, false));
        }

        void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            History.Mark("stop"); // signing out or shutting down: ExitThread may not get to run
        }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend) History.Mark("sleep");
            // Back from sleep: the TUN and the core may still be coming up, and the last
            // results are from before the sleep. Check everything, the slow checks too.
            if (e.Mode == PowerModes.Resume) Post(() => CheckSoon(5000, true));
        }

        void OnTimeChanged(object sender, EventArgs e)
        {
            // Clock or time zone changed. DateTime.Now keeps the old zone until the cache is
            // cleared, and the watchdog log is written in local time: without this its age
            // would be off by the zone difference ("自愈任务超过 5 分钟没运行").
            TimeZoneInfo.ClearCachedData();
            Post(() => CheckSoon(1000, false));
        }

        void CheckSoon(int delayMs, bool all)
        {
            _lastExitCheck = DateTime.MinValue;
            var t = new Timer { Interval = delayMs };
            t.Tick += (s, a) => { t.Stop(); t.Dispose(); Tick(all); };
            t.Start();
        }

        public void RefreshNow()
        {
            _lastExitCheck = DateTime.MinValue;
            Tick(true);
        }

        void Tick(bool forceExits)
        {
            if (Interlocked.CompareExchange(ref _localBusy, 1, 0) == 0)
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    LocalState l = null;
                    try { l = Probe.Local(); }
                    catch (Exception e) { App.Log("probe local: " + e); }
                    finally { Interlocked.Exchange(ref _localBusy, 0); }
                    if (l != null) Post(() => { _local = l; Update(); });
                });
            }
            bool due = forceExits || (DateTime.Now - _lastExitCheck).TotalSeconds >= ExitIntervalSec;
            if (due && Interlocked.CompareExchange(ref _exitBusy, 1, 0) == 0)
            {
                _lastExitCheck = DateTime.Now;
                bool slow = forceExits || (DateTime.Now - _lastSlowCheck).TotalSeconds >= SlowIntervalSec;
                if (slow) _lastSlowCheck = DateTime.Now;
                IpType known = _exits != null ? _exits.Type : null;
                IpPure knownPure = _exits != null ? _exits.Pure : null;
                IpTrust knownTrust = _exits != null ? _exits.Trust : null;
                DnsState knownDns = _exits != null ? _exits.Dns : null;
                if (_form != null && _form.Visible) Render();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    ExitState x = null;
                    try
                    {
                        x = Probe.Exits(slow, known, knownPure, knownTrust, knownDns);
                        try { x.Route = Probe.Route(); }
                        catch (Exception e) { App.Log("route: " + e.Message); }
                    }
                    catch (Exception e) { App.Log("probe exits: " + e); }
                    finally { Interlocked.Exchange(ref _exitBusy, 0); }
                    if (x != null) Post(() => OnExits(x));
                });
            }
        }

        // ------------------------------------------------------------ exit IP changes

        static string LastExitPath { get { return Path.Combine(Paths.DataDir, "last-exit.txt"); } }
        static string IpAlertOffPath { get { return Path.Combine(Paths.DataDir, "ip-alert.off"); } }

        ExitWatch _watch;                     // the overseas IP last seen working (kept across restarts)
        DateTime _expectExitChangeUntil;
        string _exitNotice;

        static bool IpAlertEnabled { get { return !File.Exists(IpAlertOffPath); } }

        public bool IpAlertOn { get { return IpAlertEnabled; } }

        public void ToggleIpAlert()
        {
            try
            {
                if (IpAlertEnabled) File.WriteAllText(IpAlertOffPath, "");
                else File.Delete(IpAlertOffPath);
            }
            catch (Exception e) { Dialog.Show("设置失败：" + e.Message, "ClashGuard"); }
        }

        /// <summary>管理节点 is about to switch or save: an IP change in the next few minutes is expected.</summary>
        public void ExpectExitChange()
        {
            _expectExitChangeUntil = DateTime.Now.AddMinutes(3);
        }

        public void DismissExitNotice()
        {
            _exitNotice = null;
            if (_form != null && _form.Visible) Render();
        }

        static string Where(string ip, string country)
        {
            return ip + (string.IsNullOrEmpty(country) ? "" : "（" + country + "）");
        }

        /// <summary>
        /// The overseas exit IP changed without a switch in 管理节点 (the residential
        /// provider rotated it, or a node was picked elsewhere): sites and accounts now see
        /// another IP. A new IP counts once a second check (15 s later) sees it too.
        /// </summary>
        void CheckExitChange(ExitState x)
        {
            ExitInfo o = x.Overseas;
            if (o == null || !o.Ok || string.IsNullOrEmpty(o.Ip) || Probe.IsLeak(x)) return; // a leak has its own alarm
            if (_watch == null)
            {
                _watch = new ExitWatch();
                try
                {
                    string[] saved = File.Exists(LastExitPath) ? File.ReadAllLines(LastExitPath) : new string[0];
                    if (saved.Length > 0 && saved[0].Trim().Length > 0)
                    {
                        _watch.LastIp = saved[0].Trim();
                        _watch.LastCountry = saved.Length > 1 ? saved[1].Trim() : "";
                    }
                }
                catch (Exception e) { App.Log("last exit: " + e.Message); }
            }
            ExitEvent ev = _watch.Observe(o.Ip, o.Country, DateTime.Now < _expectExitChangeUntil);
            if (ev == ExitEvent.Unconfirmed)
            {
                var t = new Timer { Interval = 15000 };
                t.Tick += (s, a) => { t.Stop(); t.Dispose(); RefreshNow(); };
                t.Start();
                return;
            }
            if (ev != ExitEvent.Recorded && ev != ExitEvent.Changed && ev != ExitEvent.ChangedExpected) return;
            App.Log("exit ip " + ev + " country=" + (ev == ExitEvent.Recorded ? "" : _watch.PrevCountry + "->") + _watch.LastCountry);
            try { File.WriteAllLines(LastExitPath, new[] { _watch.LastIp, _watch.LastCountry }); } catch (Exception e) { App.Log("last exit: " + e.Message); }
            if (ev != ExitEvent.Recorded) History.Mark("exit", ev == ExitEvent.ChangedExpected ? "switched" : "");
            if (ev != ExitEvent.Changed || !IpAlertEnabled) return;
            string from = Where(_watch.PrevIp, _watch.PrevCountry), to = Where(_watch.LastIp, _watch.LastCountry);
            _exitNotice = DateTime.Now.ToString("HH:mm") + " 海外出口 IP 变了：" + from + " → " + to + "\n" +
                          "不是你切换的话，先别登录重要账号：可能是住宅服务商换了 IP，或者在 Clash Verge 里选了别的节点。";
            _tray.ShowBalloonTip(10000, "海外出口 IP 变了", from + " → " + to + "\n不是你切换的话，先别登录重要账号，打开主界面看看。", ToolTipIcon.Warning);
        }

        void OnExits(ExitState x)
        {
            if (_exits != null)
            {
                // not re-checked this time
                if (x.Udp == null) x.Udp = _exits.Udp;
                if (x.Claude == null) x.Claude = _exits.Claude;
            }
            _exits = x;
            CheckExitChange(x);
            if (x.Overseas != null && !x.Overseas.Ok)
            {
                _overseasFailStreak++;
                if (_overseasFailStreak == 1)
                {
                    // One miss can be a blip: confirm in 15 s instead of alarming.
                    var t = new Timer { Interval = 15000 };
                    t.Tick += (s, a) => { t.Stop(); t.Dispose(); RefreshNow(); };
                    t.Start();
                }
            }
            else _overseasFailStreak = 0;
            Update();
        }

        bool _restrictedNotified;

        /// <summary>
        /// Antivirus (seen with Kingsoft/金山毒霸) boxes in unknown exes on the Desktop and
        /// every process they start: no AppData writes, no firewall API, no Clash pipe.
        /// We do not try to get around it; we tell the user to move the folder.
        /// </summary>
        public bool Restricted
        {
            get { return Paths.DataDirIsFallback || (_local != null && _local.FirewallSource == "注册表"); }
        }

        public static string RestrictedText
        {
            get
            {
                return (Paths.OnDesktop ? "ClashGuard 放在桌面上，" : "ClashGuard 所在的位置") +
                       "被安全软件（例如金山毒霸）限制了：读不到防火墙接口，它启动的脚本也会被拦。\n" +
                       "把整个 ClashGuard 文件夹（连同 scripts）移到 D:\\ClashGuard 这类位置再打开就好。";
            }
        }

        void Update()
        {
            if (Restricted && !_restrictedNotified)
            {
                _restrictedNotified = true;
                App.Log("restricted environment: dataFallback=" + Paths.DataDirIsFallback + " fw=" + (_local == null ? "?" : _local.FirewallSource) + " exe=" + Paths.ExeDir);
                _tray.ShowBalloonTip(10000, "ClashGuard 被安全软件限制了", FirstLine(RestrictedText.Replace("\n", " ")), ToolTipIcon.Warning);
            }
            _verdict = Probe.Evaluate(_local, _exits, _overseasFailStreak);
            History.State(_verdict.State);
            _tray.Icon = IconFor(_verdict, SystemInformation.SmallIconSize.Width);
            string tip = "ClashGuard · " + _verdict.Headline;
            _tray.Text = tip.Length > 63 ? tip.Substring(0, 62) + "…" : tip;
            Notify();
            if (_form != null && _form.Visible) Render();
        }

        void Render()
        {
            _form.Render(_local, _exits, _verdict, _exitBusy == 1, Restricted, _exitNotice);
        }

        void Notify()
        {
            Overall s = _verdict.State;
            if (s == Overall.Checking || _notified == s) return;
            Overall? prev = _notified;
            _notified = s;
            if (_runner != null) return; // the runner window already tells the story
            switch (s)
            {
                case Overall.Leak:
                case Overall.Abnormal:
                    _tray.ShowBalloonTip(10000, _verdict.Headline, FirstLine(_verdict.Advice), ToolTipIcon.Error);
                    break;
                case Overall.TunDown:
                case Overall.OverseasDown:
                case Overall.AllDown:
                case Overall.Off:
                    if (prev.HasValue) _tray.ShowBalloonTip(8000, _verdict.Headline, FirstLine(_verdict.Advice), ToolTipIcon.Warning);
                    break;
                case Overall.Protected:
                    if (prev.HasValue && prev.Value != Overall.Checking && prev.Value != Overall.NotDeployed)
                        _tray.ShowBalloonTip(5000, "已恢复：保护中", _verdict.Advice, ToolTipIcon.Info);
                    break;
            }
        }

        static string FirstLine(string s)
        {
            int i = s.IndexOf('\n');
            return i < 0 ? s : s.Substring(0, i);
        }

        // ------------------------------------------------------------ styling

        static void StyleFor(Verdict v, out Color color, out Glyph glyph)
        {
            switch (v.Severity)
            {
                case Severity.Good: color = Icons.Green; glyph = Glyph.Check; break;
                case Severity.Info: color = Icons.Green; glyph = Glyph.Bang; break;
                case Severity.Warn: color = Icons.Amber; glyph = v.State == Overall.Off ? Glyph.Dash : Glyph.Bang; break;
                case Severity.Bad: color = Icons.Red; glyph = Glyph.Bang; break;
                default: color = Icons.Gray; glyph = Glyph.Dash; break;
            }
        }

        public static Icon IconFor(Verdict v, int size)
        {
            Color c; Glyph g;
            StyleFor(v, out c, out g);
            return Icons.Get(c, g, size);
        }

        public static Bitmap BitmapFor(Verdict v, int size)
        {
            Color c; Glyph g;
            StyleFor(v, out c, out g);
            return Icons.Draw(c, g, size);
        }

        public static Color ColorFor(Verdict v)
        {
            Color c; Glyph g;
            StyleFor(v, out c, out g);
            return c == Icons.Gray ? Theme.Text : c;
        }

        // ------------------------------------------------------------ actions

        static ToolStripMenuItem Item(string text, char glyph, Action click)
        {
            var mi = new ToolStripMenuItem(text);
            if (glyph != '\0') mi.Image = Theme.GlyphBitmap(glyph, Theme.Muted, Ui.Px(16));
            if (click != null) mi.Click += (s, e) => click();
            return mi;
        }

        void UpdateMenu()
        {
            LocalState l = _local;
            bool deployed = l != null && l.Deployed;
            bool on = deployed && !l.OffFlag && l.KillSwitchOn;
            _miHeadline.Text = _verdict.Headline;
            Image old = _miHeadline.Image;
            _miHeadline.Image = BitmapFor(_verdict, Ui.Px(16));
            if (old != null) old.Dispose();
            // One item: off while protected, on otherwise (on a fresh machine it opens the wizard).
            _miToggle.Text = on ? "关闭断网保护（临时）…" : deployed ? "开启断网保护" : "开始部署…";
            _miToggle.Enabled = on ? deployed : Paths.ScriptsDir != null;
            _miRestore.Enabled = RestoreAvailable;
            _miAcceptance.Enabled = Paths.ScriptsDir != null;
            bool auto = false;
            try { auto = Shell.AutostartEnabled; } catch { }
            _miAutostart.Checked = auto;
            _miIpAlert.Checked = IpAlertEnabled;
            _miUpdate.Visible = _update != null;
            if (_update != null) _miUpdate.Text = "更新到 " + _update.Tag + "…";
        }

        public void RunAcceptance(IWin32Window owner)
        {
            RunAction(ScriptAction.Acceptance(), owner);
        }

        /// <summary>The disruptive tests 9-11 (briefly offline), after a confirmation.</summary>
        public void RunDisruptive(IWin32Window owner)
        {
            DialogResult r = Dialog.Show(owner,
                "这三项会故意制造故障，看程序会不会绕过代理、用真实 IP 上网：\n\n" +
                "• 9：把出口临时切到一个不通的节点（只用住宅时临时挡住住宅），再切回原来的。\n" +
                "• 10：停掉 Clash Verge 服务，再启动。\n" +
                "• 11：退出 Clash Verge 界面，再打开。\n\n" +
                "大约 2-5 分钟，期间会短暂断网，每一步都会自动恢复。会弹管理员确认（UAC），开始后中途不能停。",
                "ClashGuard · 运行破坏性验收 9-11？", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                "开始验收", "先不跑");
            if (r == DialogResult.Yes) RunAction(ScriptAction.Disruptive(), owner);
        }

        public void ShowStatus()
        {
            if (_form == null || _form.IsDisposed)
            {
                _form = new StatusForm(this);
            }
            Render();
            if (!_form.Visible) _form.ShowRestored();
            if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
            _form.Activate();
        }

        public LocalState Local { get { return _local; } }

        public bool RestoreAvailable { get { return _local != null && _local.RestoreAvailable; } }

        public void ToggleProtection(IWin32Window owner)
        {
            LocalState l = _local;
            bool on = l != null && l.Deployed && !l.OffFlag && l.KillSwitchOn;
            if (on) TurnOff(owner);
            else TurnOn(owner);
        }

        /// <summary>
        /// Asks before turning protection off: once UAC is accepted the script cannot be
        /// stopped midway (it is rewriting the firewall). "No" is the default button.
        /// </summary>
        public bool ConfirmOff(IWin32Window owner)
        {
            DialogResult r = Dialog.Show(owner,
                "关闭以后，代理一旦断开，所有程序会直接用你的真实 IP 上网，不会再自动断网。\n\n" +
                "• 接下来会弹管理员确认（UAC），点「是」后马上开始执行，中途不能停。\n" +
                "• 关完如果发现点错了，执行窗口里有「重新开启保护」，大约 1-2 分钟恢复。\n\n" +
                "只是上不了网的话，先试试打开 Clash Verge 等 1 分钟。",
                "ClashGuard · 确定要关闭断网保护吗？", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                "关闭保护", "先不关");
            return r == DialogResult.Yes;
        }

        public void TurnOff(IWin32Window owner)
        {
            if (ConfirmOff(owner)) RunAction(ScriptAction.Off(), owner);
        }

        /// <summary>Re-enable an existing deploy, or start the wizard on a fresh machine.</summary>
        void TurnOn(IWin32Window owner)
        {
            LocalState l = _local;
            if (l == null || !l.Deployed) ShowWizard();
            else RunAction(ScriptAction.On(), owner);
        }

        // The tools open as pages of the main window (no windows of their own).

        public void ShowWizard()
        {
            ShowStatus();
            _form.OpenWizard();
        }

        public void ShowNodes()
        {
            ShowStatus();
            _form.OpenNodes();
        }

        public void ConfirmRestore(IWin32Window owner)
        {
            DialogResult r = Dialog.Show(owner,
                "恢复到部署 ClashGuard 之前的状态：\n\n" +
                "• 删除 ClashGuard 的过滤规则和自愈任务（旧版改过的防火墙也恢复原样）\n" +
                "• Clash Verge 配置恢复成部署前的备份\n" +
                "• 原来用 v2rayN 的，会切回 v2rayN\n\n" +
                "只是想临时关掉保护的话，用「关闭断网保护」就够了。",
                "ClashGuard · 恢复到部署前？", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                "恢复到部署前", "取消");
            if (r == DialogResult.Yes) RunAction(ScriptAction.Restore(), owner);
        }

        /// <summary>
        /// Opens the runner window for <paramref name="a"/>. Returns false when nothing was
        /// started (another run is open, or the user declined). <paramref name="done"/> gets
        /// the exit code, or null when UAC was declined / the script never started.
        /// </summary>
        public bool RunAction(ScriptAction a, IWin32Window owner, Action<int?> done = null)
        {
            if (_runner != null && !_runner.IsDisposed)
            {
                if (_runner.Busy)
                {
                    ShowStatus();
                    _form.OpenRunner(_runner);
                    Dialog.Show(_form, "还有一个操作没结束（" + _runner.Action.Title + "），等它跑完再试。", "ClashGuard");
                    return false;
                }
                _runner.Close(); // finished: its page makes way for the new run
            }
            if (Restricted)
            {
                string extra = a.Key == "off"
                    ? "\n\n急着恢复网络的话，双击桌面上的「ClashGuard 恢复网络」，它不受这个限制。"
                    : "";
                DialogResult r = Dialog.Show(owner,
                    RestrictedText + "\n\n现在执行「" + a.Title + "」很可能被拦，或者只做一半。" + extra + "\n\n仍要继续吗？",
                    "ClashGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2, "仍要继续", "取消");
                if (r != DialogResult.Yes) return false;
            }
            _runner = new RunnerForm(a);
            _runner.ExportDiagnostics = () => ExportDiagnostics(_form);
            if (a.Key == "off")
            {
                // Undo for a misclick: offered once protection is off.
                _runner.FollowUpText = "点错了？重新开启保护";
                _runner.FollowUp = () => TurnOn(null);
            }
            _runner.Finished += r =>
            {
                RefreshNow();
                if (done != null)
                {
                    try { done(r.ExitCode); } catch (Exception e) { App.Log("run callback: " + e); }
                }
            };
            _runner.FormClosed += (s, e) => { if (s == _runner) _runner = null; RefreshNow(); };
            ShowStatus();
            _form.OpenRunner(_runner);
            return true;
        }

        /// <summary>The 导出诊断包 page, exporting right away.</summary>
        public void ExportDiagnostics(IWin32Window owner)
        {
            ShowStatus();
            _form.OpenDiagnostics(true);
        }

        /// <summary>Writes the diagnostics zip to the desktop and returns its path (throws on failure).</summary>
        public string ExportDiagnosticsZip()
        {
            string zip = Diagnostics.Export(_local, _exits, _verdict);
            App.Log("diagnostics " + zip);
            return zip;
        }

        public void ShowOfflineHelp(IWin32Window owner)
        {
            ShowStatus();
            _form.OpenHelp();
        }

        public void OpenClashVerge()
        {
            string exe = Paths.FindClashVergeExe();
            if (exe == null)
            {
                Dialog.Show("没找到 Clash Verge。", "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Shell.Open(exe);
        }

        public bool AutostartOn
        {
            get
            {
                try { return Shell.AutostartEnabled; }
                catch { return false; }
            }
        }

        public void ToggleAutostart()
        {
            try { Shell.SetAutostart(!Shell.AutostartEnabled); }
            catch (Exception e) { Dialog.Show("设置失败：" + e.Message, "ClashGuard"); }
        }

        public void CreateShortcut(bool interactive)
        {
            if (!File.Exists(Paths.OffScript))
            {
                if (interactive)
                    Dialog.Show("还没部署 ClashGuard（找不到 " + Paths.OffScript + "），部署后再创建。", "ClashGuard",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                Shell.CreateEmergencyShortcut();
                App.Log("emergency shortcut " + Shell.EmergencyShortcutPath);
                if (interactive)
                    Dialog.Show("已在桌面创建「ClashGuard 恢复网络」。\n断网且托盘打不开时双击它，在管理员确认里点「是」。",
                        "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception e)
            {
                App.Log("shortcut: " + e);
                if (interactive) Dialog.Show("创建失败：" + e.Message, "ClashGuard");
            }
        }

        public void Quit() { ExitThread(); }

        // ------------------------------------------------------------ updates

        Release _update;     // a release newer than this one, once a check found it
        bool _updateBusy;
        Timer _updateTimer;

        public Release UpdateAvailable { get { return _update; } }

        public bool UpdateCheckOn { get { return Updater.AutoCheck; } }

        public void ToggleUpdateCheck()
        {
            try { Updater.SetAutoCheck(!Updater.AutoCheck); }
            catch (Exception e) { Dialog.Show("设置失败：" + e.Message, "ClashGuard"); }
        }

        /// <summary>
        /// The daily check: what the last one found right away, then (90 s after start, once
        /// the network and the TUN are up, and every hour after) a new one if a day has passed.
        /// </summary>
        void StartUpdateChecks()
        {
            DateTime at;
            Release cached = Updater.Cached(out at);
            if (Updater.AutoCheck && Updater.IsNewer(cached)) _update = cached;
            string last = Updater.TakeLastResult();
            if (last != null) App.Log("update: " + last);
            _updateTimer = new Timer { Interval = 90 * 1000 };
            _updateTimer.Tick += (s, e) =>
            {
                _updateTimer.Interval = 60 * 60 * 1000;
                if (Updater.Due) CheckForUpdate(false, null);
            };
            _updateTimer.Start();
        }

        /// <summary>
        /// Asks GitHub for the latest release. <paramref name="asked"/> (检查更新): says what it
        /// found, and offers the update; otherwise a balloon, once per new version.
        /// </summary>
        public void CheckForUpdate(bool asked, IWin32Window owner)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Release r = null;
                Exception err = null;
                try { r = Updater.Latest(); }
                catch (Exception e) { err = e; App.Log("update check: " + e.Message); }
                Post(() => OnUpdateChecked(r, err, asked, owner));
            });
        }

        void OnUpdateChecked(Release r, Exception err, bool asked, IWin32Window owner)
        {
            if (r != null)
            {
                _update = Updater.IsNewer(r) ? r : null;
                if (_update != null) App.Log("update: " + r.Tag + " available");
                if (_form != null && !_form.IsDisposed) _form.UpdateChanged();
            }
            if (!asked)
            {
                if (_update != null && Updater.FirstNotice(_update))
                    _tray.ShowBalloonTip(10000, "ClashGuard 有新版本 " + _update.Tag,
                        "右键托盘图标 →「更新到 " + _update.Tag + "」，或者在主界面左边点「更新」。", ToolTipIcon.Info);
                return;
            }
            if (err != null)
            {
                if (Dialog.Show(owner, Updater.Explain(err) + "。\n\n也可以打开发布页，手动下载新版解压覆盖。", "ClashGuard · 检查更新没成功",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2, "打开发布页", "关闭") == DialogResult.Yes)
                    Shell.Open(Updater.ReleasesPage);
                return;
            }
            if (_update == null)
                Dialog.Show(owner, "现在用的 " + App.Version + " 就是 GitHub 上最新的版本。", "ClashGuard · 已经是最新版本",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            else StartUpdate(owner);
        }

        /// <summary>
        /// 更新到 vX: asks (with what changed), downloads and checks the release, then hands over to
        /// the script that copies it over this folder and starts it, and exits.
        /// </summary>
        public void StartUpdate(IWin32Window owner)
        {
            Release r = _update;
            if (r == null || _updateBusy) return;
            if (_runner != null && !_runner.IsDisposed && _runner.Busy)
            {
                Dialog.Show(owner, "还有一个操作没结束（" + _runner.Action.Title + "），等它跑完再更新。", "ClashGuard");
                return;
            }
            string why = Updater.CannotReplace();
            if (why != null)
            {
                if (Dialog.Show(owner, why, "ClashGuard · 没法自动更新", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2, "打开发布页", "关闭") == DialogResult.Yes)
                    Shell.Open(r.Page);
                return;
            }
            string notes = Updater.Summary(r);
            DialogResult go = Dialog.Show(owner,
                "现在是 " + App.Version + "。" + (notes.Length > 0 ? "这次的改动：\n" + notes : "改动见 GitHub 发布页。") + "\n\n" +
                "会从 GitHub 下载新版，校验后替换程序文件夹里的文件，再自动重新打开 ClashGuard，大约半分钟。断网保护一直有效，节点和设置都会保留。",
                "ClashGuard · 更新到 " + r.Tag + "？", MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1,
                "下载并更新", "以后再说");
            if (go != DialogResult.Yes) return;
            _updateBusy = true;
            try
            {
                using (var f = new UpdateForm(r))
                {
                    DialogResult res = f.ShowDialog();
                    if (res == DialogResult.OK && f.Folder != null)
                    {
                        Updater.Apply(f.Folder, r);
                        ExitThread();
                        return;
                    }
                    if (res == DialogResult.Cancel) return;
                    App.Log("update download: " + f.Error);
                    if (Dialog.Show(owner, (f.Error == null ? "未知错误" : Updater.Explain(f.Error)) + "。\n\n可以再点一次更新，或者打开发布页手动下载新版解压覆盖。",
                            "ClashGuard · 更新没成功", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                            "打开发布页", "关闭") == DialogResult.Yes)
                        Shell.Open(r.Page);
                }
            }
            catch (Exception e)
            {
                App.Log("update: " + e);
                Dialog.Show(owner, e.Message, "ClashGuard · 更新没成功", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { _updateBusy = false; }
        }

        protected override void ExitThreadCore()
        {
            if (_runner != null && !_runner.IsDisposed && _runner.Busy)
            {
                Dialog.Show("还有脚本在运行，等它结束再退出。", "ClashGuard");
                return;
            }
            History.Mark("stop");
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionEnding -= OnSessionEnding;
            SystemEvents.TimeChanged -= OnTimeChanged;
            if (_showWait != null) _showWait.Unregister(null);
            _timer.Stop();
            if (_updateTimer != null) _updateTimer.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            if (_form != null) _form.Dispose();
            _ui.Dispose();
            base.ExitThreadCore();
        }
    }
}
