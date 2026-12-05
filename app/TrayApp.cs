using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text;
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
        readonly ToolStripMenuItem _miHeadline, _miToggle, _miPause, _miRestore, _miAcceptance, _miAutostart, _miIpAlert, _miUpdate;

        /// <summary>How long 暂停保护 can pause, in minutes (the menu's choices).</summary>
        public static readonly int[] PauseChoices = { 5, 15, 30, 60, 120 };
        readonly Timer _timer;
        readonly EventWaitHandle _showSignal;
        RegisteredWaitHandle _showWait;
        StatusForm _form;
        RunnerForm _runner;

        LocalState _local;
        ExitState _exits;
        Verdict _verdict = new Verdict { State = Overall.Checking, Severity = Severity.Neutral, Headline = L.T("正在检查…", "Checking…") };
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
            _miHeadline = Item(L.T("正在检查…", "Checking…"), '\0', ShowStatus);
            _miHeadline.Font = Theme.Strong;
            _menu.Items.Add(_miHeadline);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(Item(L.T("打开主界面", "Open ClashGuard"), Theme.GlyphHome, ShowStatus));
            _menu.Items.Add(Item(L.T("管理节点（更换住宅 / 添加跳板）…", "Manage nodes (change the residential / add jumps)…"), Theme.GlyphSwitch, ShowNodes));
            _menu.Items.Add(Item(L.T("立即检查", "Check now"), Theme.GlyphRefresh, RefreshNow));
            _miUpdate = Item(L.T("更新", "Update"), Theme.GlyphDownload, () => StartUpdate(null));
            _miUpdate.Visible = false; // once a newer release is found
            _menu.Items.Add(_miUpdate);
            _menu.Items.Add(new ToolStripSeparator());
            _miToggle = Item(L.T("关闭断网保护（临时）", "Turn protection off (for now)"), Theme.GlyphPower, () => ToggleProtection(null));
            _menu.Items.Add(_miToggle);
            _miPause = Item(L.T("暂停断网保护", "Pause protection"), Theme.GlyphPause, null);
            _miPause.DropDown.Renderer = new MenuRenderer();
            _miPause.DropDown.BackColor = Theme.Surface;
            foreach (int m in PauseChoices)
            {
                int minutes = m;
                _miPause.DropDownItems.Add(Item(ScriptAction.Duration(minutes), '\0', () => PauseProtection(null, minutes)));
            }
            _menu.Items.Add(_miPause);
            _miAcceptance = Item(L.T("运行普通验收", "Run the acceptance"), Theme.GlyphTasks, () => RunAcceptance(null));
            _menu.Items.Add(_miAcceptance);
            _menu.Items.Add(new ToolStripSeparator());
            var sub = Item(L.T("更多", "More"), Theme.GlyphMore, null);
            sub.DropDown.Renderer = new MenuRenderer();
            sub.DropDown.BackColor = Theme.Surface;
            sub.DropDownItems.Add(Item(L.T("部署向导（首次使用 / 重新部署）…", "Setup wizard (first use / set up again)…"), Theme.GlyphSettings, ShowWizard));
            sub.DropDownItems.Add(Item(L.T("导出诊断包", "Export diagnostics"), Theme.GlyphPackage, () => ExportDiagnostics(null)));
            sub.DropDownItems.Add(Item(L.T("打开 Clash Verge", "Open Clash Verge"), Theme.GlyphOpen, OpenClashVerge));
            _miRestore = Item(L.T("恢复到部署前…", "Restore the pre-install state…"), Theme.GlyphUndo, () => ConfirmRestore(null));
            sub.DropDownItems.Add(_miRestore);
            sub.DropDownItems.Add(new ToolStripSeparator());
            _miAutostart = Item(L.T("开机自动启动", "Start at login"), '\0', ToggleAutostart);
            sub.DropDownItems.Add(_miAutostart);
            _miIpAlert = Item(L.T("海外出口 IP 变化提醒", "Alert when the overseas exit IP changes"), '\0', ToggleIpAlert);
            sub.DropDownItems.Add(_miIpAlert);
            sub.DropDownItems.Add(Item(L.T("在桌面创建「恢复网络」快捷方式", "Create a \"Get the network back\" desktop shortcut"), Theme.GlyphLink, () => CreateShortcut(true)));
            sub.DropDownItems.Add(Item(L.T("检查更新", "Check for updates"), Theme.GlyphRefresh, () => CheckForUpdate(true, null)));
            sub.DropDownItems.Add(Item(L.T("关于 ClashGuard ", "About ClashGuard ") + App.Version, Theme.GlyphInfo, () => Shell.Open(Paths.RepoUrl)));
            _menu.Items.Add(sub);
            _menu.Items.Add(Item(L.T("无法上网怎么办？", "Cannot get online?"), Theme.GlyphHelp, () => ShowOfflineHelp(null)));
            _menu.Items.Add(Item(L.T("退出 ClashGuard", "Quit ClashGuard"), Theme.GlyphCancel, ExitThread));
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
            _tray.BalloonTipClicked += (s, e) =>
            {
                Action a = _balloonClick;
                _balloonClick = null;
                if (a != null) a(); else ShowStatus();
            };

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
            History.Mark("start", App.Version);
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
            Balloon(8000, L.T("ClashGuard 仍在后台运行", "ClashGuard is still running"),
                L.T("窗口已关闭，断网保护和检查照常进行。单击右下角的盾牌图标可打开窗口；右键选择「退出 ClashGuard」才会退出。", "The window is closed; protection and checks go on as usual. Click the shield icon at the bottom right to open the window, or right-click it and choose Quit ClashGuard to quit."), ToolTipIcon.Info);
        }

        void FirstRun()
        {
            try { Shell.SetAutostart(true); } catch (Exception e) { App.Log("autostart: " + e.Message); }
            if (File.Exists(Paths.OffScript) && !File.Exists(Shell.EmergencyShortcutPath)) CreateShortcut(false);
            Balloon(8000, L.T("ClashGuard 已在右下角运行", "ClashGuard is running at the bottom right"),
                L.T("盾牌的颜色表示状态：绿色为保护中，橙色为需要注意，红色为存在问题。单击查看详情，右键打开菜单。", "The shield's color shows the state: green is protected, orange needs attention, red is a problem. Click it for details, right-click for the menu."), ToolTipIcon.Info);
        }

        void Post(Action a)
        {
            try { if (!_ui.IsDisposed) _ui.BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        Action _balloonClick;

        /// <summary>A tray balloon; clicking it runs <paramref name="click"/> (default: open the main window).</summary>
        void Balloon(int ms, string title, string text, ToolTipIcon icon, Action click = null)
        {
            _balloonClick = click;
            _tray.ShowBalloonTip(ms, title, text, icon);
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
                        x = Probe.Exits(slow, known, knownPure, knownTrust, knownDns, forceExits);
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
            catch (Exception e) { Dialog.Show(L.T("设置失败：", "Could not save the setting: ") + e.Message, "ClashGuard"); }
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
            return ip + (string.IsNullOrEmpty(country) ? "" : L.T("（", " (") + country + L.T("）", ")"));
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
            _exitNotice = DateTime.Now.ToString("HH:mm") + L.T(" 海外出口 IP 发生变化：", " The overseas exit IP changed: ") + from + " → " + to + "\n" +
                          L.T("如果并非你本人切换，请暂时不要登录重要账号：可能是住宅服务商更换了 IP，或在 Clash Verge 中选择了其他节点。", "If you did not switch it yourself, hold off on signing in to important accounts: the residential provider may have changed the IP, or another node was picked in Clash Verge.");
            Balloon(10000, L.T("海外出口 IP 发生变化", "The overseas exit IP changed"), from + " → " + to + L.T("\n如果并非你本人切换，请暂时不要登录重要账号，并打开主界面查看。", "\nIf you did not switch it yourself, hold off on signing in to important accounts, and open ClashGuard to look."), ToolTipIcon.Warning);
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
                return (Paths.OnDesktop ? L.T("ClashGuard 放在桌面上，", "ClashGuard is on the Desktop, which ") : L.T("ClashGuard 所在的位置", "ClashGuard's location ")) +
                       L.T("受到安全软件（例如金山毒霸）的限制：无法读取防火墙接口，它启动的脚本也会被拦截。\n", "is restricted by security software (such as Kingsoft Antivirus): the firewall interface cannot be read, and the scripts it starts get blocked too.\n") +
                       L.T("请将整个 ClashGuard 文件夹（包括 scripts）移动到 D:\\ClashGuard 等位置后重新打开。", "Move the whole ClashGuard folder (with scripts) somewhere like D:\\ClashGuard and open it again.");
            }
        }

        void Update()
        {
            if (Restricted && !_restrictedNotified)
            {
                _restrictedNotified = true;
                App.Log("restricted environment: dataFallback=" + Paths.DataDirIsFallback + " fw=" + (_local == null ? "?" : _local.FirewallSource) + " exe=" + Paths.ExeDir);
                Balloon(10000, L.T("ClashGuard 受到安全软件限制", "ClashGuard is restricted by security software"), FirstLine(RestrictedText.Replace("\n", " ")), ToolTipIcon.Warning);
            }
            _verdict = Probe.Evaluate(_local, _exits, _overseasFailStreak);
            History.State(_verdict.State, _local != null && _local.Paused);
            _tray.Icon = IconFor(_verdict, SystemInformation.SmallIconSize.Width);
            string tip = "ClashGuard · " + _verdict.Headline;
            _tray.Text = tip.Length > 63 ? tip.Substring(0, 62) + "…" : tip;
            if (!Notify()) NotifyOnce();
            CheckVergeUpdate();
            if (_form != null && _form.Visible) Render();
        }

        // ------------------------------------------------------------ Clash Verge updates

        static string VergeSeenPath { get { return Path.Combine(Paths.DataDir, "verge-version.txt"); } }
        static string VergeAcceptanceOffPath { get { return Path.Combine(Paths.DataDir, "verge-acceptance.off"); } }

        string _vergeNew;          // a Clash Verge version not checked yet
        DateTime _vergeNewSeen;
        QuietRun _quiet;           // the acceptance that runs after a Clash Verge update

        /// <summary>设置 → Clash Verge 更新后自动验收 (on unless turned off).</summary>
        public bool VergeAcceptanceOn { get { return !File.Exists(VergeAcceptanceOffPath); } }

        public void ToggleVergeAcceptance()
        {
            try
            {
                if (VergeAcceptanceOn) File.WriteAllText(VergeAcceptanceOffPath, "");
                else File.Delete(VergeAcceptanceOffPath);
            }
            catch (Exception e) { Dialog.Show(L.T("设置失败：", "Could not save the setting: ") + e.Message, "ClashGuard"); }
        }

        static void SaveVergeSeen(string version)
        {
            try { File.WriteAllText(VergeSeenPath, version, new UTF8Encoding(false)); }
            catch (Exception e) { App.Log("verge-version.txt: " + e.Message); }
        }

        /// <summary>
        /// Clash Verge was updated (its exe has another version than last time, also when the update
        /// happened while ClashGuard was not running): once it has settled (2 minutes, and protected
        /// again, or 10 minutes whatever the state), run 普通验收 in the background and tell the
        /// result. An update can turn off TUN or service mode, or move the core.
        /// </summary>
        void CheckVergeUpdate()
        {
            LocalState l = _local;
            if (l == null || string.IsNullOrEmpty(l.VergeVersion) || _quiet != null) return;
            string seen;
            try { seen = File.Exists(VergeSeenPath) ? File.ReadAllText(VergeSeenPath, Encoding.UTF8).Trim() : ""; }
            catch { return; }
            if (seen == l.VergeVersion) { _vergeNew = null; return; }
            Overall s = _verdict.State;
            // The first time, or nothing to check: protection is off or not deployed, the feature is off.
            if (seen.Length == 0 || !VergeAcceptanceOn || s == Overall.Off || s == Overall.NotDeployed || Paths.ScriptsDir == null)
            {
                if (seen.Length > 0)
                {
                    App.Log("clash verge " + seen + " -> " + l.VergeVersion + ": no acceptance (state " + s + ", auto " + VergeAcceptanceOn + ")");
                    History.Mark("verge", l.VergeVersion);
                }
                SaveVergeSeen(l.VergeVersion);
                _vergeNew = null;
                return;
            }
            if (_vergeNew != l.VergeVersion)
            {
                _vergeNew = l.VergeVersion;
                _vergeNewSeen = DateTime.Now;
                App.Log("clash verge " + seen + " -> " + l.VergeVersion + ": acceptance once it has settled");
                History.Mark("verge", l.VergeVersion);
                return;
            }
            double waited = (DateTime.Now - _vergeNewSeen).TotalMinutes;
            if (waited < 2 || s == Overall.Checking || (s != Overall.Protected && waited < 10)) return;
            if (_runner != null && !_runner.IsDisposed && _runner.Busy) return; // after the user's own run
            SaveVergeSeen(l.VergeVersion); // once per version, whatever the result
            _vergeNew = null;
            string to = l.VergeVersion;
            try
            {
                _quiet = QuietRun.Start(ScriptAction.Acceptance(), r => { _quiet = null; OnVergeAcceptance(to, r); });
            }
            catch (Exception e)
            {
                App.Log("verge acceptance: " + e.Message);
                return;
            }
            Balloon(8000, L.T("Clash Verge 已更新到 " + to, "Clash Verge was updated to " + to),
                L.T("正在自动运行普通验收（不会断网，约 1 分钟），检查断网保护和防泄漏设置是否仍然有效。",
                    "Running the quiet acceptance tests now (no outage, about a minute) to check that protection and the leak settings still hold."),
                ToolTipIcon.Info, OpenAcceptance);
        }

        void OnVergeAcceptance(string version, QuietRun r)
        {
            int pass = r.Tests.Count(t => t.State == "PASS"), fail = r.Tests.Count(t => t.State == "FAIL");
            if (r.Tests.Count == 0)
                Balloon(10000, L.T("Clash Verge 更新后的自动验收没有完成", "The acceptance run after the Clash Verge update did not finish"),
                    L.T("点击打开「验收」页查看日志，或手动运行普通验收。", "Click to open the Acceptance page and see the log, or run the quiet tests yourself."),
                    ToolTipIcon.Warning, OpenAcceptance);
            else if (fail == 0)
                Balloon(8000, L.T("Clash Verge " + version + "：普通验收全部通过", "Clash Verge " + version + ": all quiet tests passed"),
                    L.T("更新后断网保护和防泄漏设置均正常（通过 " + pass + " 项）。", "Protection and the leak settings work after the update (" + pass + " passed)."),
                    ToolTipIcon.Info, OpenAcceptance);
            else
            {
                TestResult first = r.Tests.First(t => t.State == "FAIL");
                Balloon(15000, L.T("Clash Verge 更新后，普通验收有 " + fail + " 项未通过", "After the Clash Verge update, " + fail + " quiet test" + (fail == 1 ? "" : "s") + " failed"),
                    RunnerForm.TestLabel(first.Number) + ". " + RunnerForm.TestName(first.Number) + "\n" +
                    L.T("点击查看详情。更新可能关闭了虚拟网卡或服务模式，请在 Clash Verge 中检查。", "Click for details. The update may have turned off TUN or service mode: check them in Clash Verge."),
                    ToolTipIcon.Warning, OpenAcceptance);
            }
            RefreshNow();
        }

        void OpenAcceptance()
        {
            ShowStatus();
            _form.OpenAcceptancePage();
        }

        /// <summary>Starts ClashGuard again (after 设置 → 语言): a new process waits for this one to exit.</summary>
        public void Restart()
        {
            if (_runner != null && !_runner.IsDisposed && _runner.Busy)
            {
                Dialog.Show(L.T("仍有脚本正在运行，请等它结束后再重新启动。", "A script is still running. Restart once it has finished."), "ClashGuard");
                return;
            }
            try
            {
                using (System.Diagnostics.Process me = System.Diagnostics.Process.GetCurrentProcess())
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, "--relaunch " + me.Id) { UseShellExecute = false });
            }
            catch (Exception e)
            {
                App.Log("restart: " + e.Message);
                Dialog.Show(L.T("无法重新启动：", "Could not restart: ") + e.Message, "ClashGuard");
                return;
            }
            ExitThread();
        }

        static string DirectMissingNotifiedPath { get { return Path.Combine(Paths.DataDir, "direct-missing-notified.txt"); } }
        static string FolderNotifiedPath { get { return Path.Combine(Paths.DataDir, "folder-acl-notified.txt"); } }

        /// <summary>
        /// Things to fix that do not change the state, one balloon each: a direct program whose
        /// file is gone (again after it came back), and other accounts able to change the program
        /// folder (once per folder). Not while protection is off or broken: that has its own.
        /// </summary>
        void NotifyOnce()
        {
            LocalState l = _local;
            if (l == null || _runner != null || _verdict.State != Overall.Protected) return;
            try
            {
                List<string> missing = l.MissingDirectApps;
                var told = new List<string>(File.Exists(DirectMissingNotifiedPath) ? File.ReadAllLines(DirectMissingNotifiedPath, Encoding.UTF8) : new string[0]);
                List<string> fresh = missing.Where(p => !told.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
                // Forget the ones that are back, so they are mentioned again if they go missing again.
                List<string> keep = told.Where(p => missing.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
                if (fresh.Count > 0 || keep.Count != told.Count)
                    File.WriteAllLines(DirectMissingNotifiedPath, keep.Concat(fresh), new UTF8Encoding(false));
                if (fresh.Count > 0)
                {
                    App.Log("direct apps missing: " + string.Join(", ", fresh));
                    Balloon(10000, L.T("直连程序找不到了", "A direct program is missing"), Probe.MissingDirectText(fresh), ToolTipIcon.Warning);
                    return;
                }

                FolderAcl.Result f = l.Folder;
                if (f == null || f.Writers.Count == 0) return;
                string key = f.Dir + "|" + string.Join(",", f.Writers);
                if (File.Exists(FolderNotifiedPath) && File.ReadAllText(FolderNotifiedPath, Encoding.UTF8).Trim() == key) return;
                File.WriteAllText(FolderNotifiedPath, key, new UTF8Encoding(false));
                App.Log("program folder writable by others: " + key);
                Balloon(10000, L.T("程序文件夹的权限需要收紧", "The program folder's permissions need tightening"), Probe.FolderText(f), ToolTipIcon.Warning);
            }
            catch (Exception e) { App.Log("notify once: " + e.Message); }
        }

        void Render()
        {
            _form.Render(_local, _exits, _verdict, _exitBusy == 1, Restricted, _exitNotice);
        }

        /// <summary>A balloon when the state changes; true when one was shown.</summary>
        bool Notify()
        {
            Overall s = _verdict.State;
            if (s == Overall.Checking || _notified == s) return false;
            Overall? prev = _notified;
            _notified = s;
            if (_runner != null) return false; // the runner window already tells the story
            switch (s)
            {
                case Overall.Leak:
                case Overall.Abnormal:
                    Balloon(10000, _verdict.Headline, FirstLine(_verdict.Advice), ToolTipIcon.Error);
                    return true;
                case Overall.TunDown:
                case Overall.OverseasDown:
                case Overall.AllDown:
                case Overall.Off:
                    if (!prev.HasValue) return false;
                    Balloon(8000, _verdict.Headline, FirstLine(_verdict.Advice), ToolTipIcon.Warning);
                    return true;
                case Overall.Protected:
                    if (!prev.HasValue || prev.Value == Overall.Checking || prev.Value == Overall.NotDeployed) return false;
                    Balloon(5000, L.T("已恢复：保护中", "Back to normal: protected"), _verdict.Advice, ToolTipIcon.Info);
                    return true;
            }
            return false;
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
            bool paused = deployed && l.Paused;
            // One item: off while protected, resume while paused, on otherwise (on a fresh machine it opens the wizard).
            _miToggle.Text = on ? L.T("关闭断网保护（临时）…", "Turn protection off (for now)…") : paused ? L.T("立即恢复断网保护", "Resume protection now") : deployed ? "开启断网保护" : "开始部署…";
            _miToggle.Enabled = on ? deployed : Paths.ScriptsDir != null;
            _miPause.Visible = on;
            _miPause.Enabled = Paths.ScriptsDir != null;
            _miRestore.Enabled = RestoreAvailable;
            _miAcceptance.Enabled = Paths.ScriptsDir != null;
            bool auto = false;
            try { auto = Shell.AutostartEnabled; } catch { }
            _miAutostart.Checked = auto;
            _miIpAlert.Checked = IpAlertEnabled;
            _miUpdate.Visible = _update != null;
            if (_update != null) _miUpdate.Text = L.T("更新到 ", "Update to ") + _update.Tag + "…";
        }

        public void RunAcceptance(IWin32Window owner)
        {
            RunAction(ScriptAction.Acceptance(), owner);
        }

        /// <summary>破坏性验收 (the scripts' 9-11; briefly offline), after a confirmation.</summary>
        public void RunDisruptive(IWin32Window owner)
        {
            DialogResult r = Dialog.Show(owner,
                L.T("破坏性验收会依次制造三种故障，检查程序是否会绕过代理、使用真实 IP 联网：\n\n", "The disruptive acceptance causes three faults one after another and checks that no program goes around the proxy with the real IP:\n\n") +
                L.T("• 1：把出口临时切换到一个不可用的节点（只用住宅时，临时屏蔽住宅），结束后切回原节点。\n", "• 1: switches the exit to a dead node for a while (with residential only, blocks the residential for a while), then switches back.\n") +
                L.T("• 2：停止 Clash Verge 服务，结束后重新启动。\n", "• 2: stops the Clash Verge service, then starts it again.\n") +
                L.T("• 3：退出 Clash Verge 界面，结束后重新打开。\n\n", "• 3: closes the Clash Verge window, then opens it again.\n\n") +
                L.T("约需 2-5 分钟，期间会短暂断网，每项结束后自动恢复。需要管理员确认（UAC），开始后不能中途停止。", "It takes about 2-5 minutes. The network drops for short spells and comes back after each step. It needs administrator approval (UAC) and cannot be stopped once started."),
                L.T("ClashGuard · 运行破坏性验收？", "ClashGuard · Run the disruptive acceptance?"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                L.T("开始验收", "Start"), L.T("暂不运行", "Not now"));
            if (r == DialogResult.Yes) RunAction(ScriptAction.Disruptive(), owner);
        }

        /// <summary>
        /// Saves the programs set to go direct and puts the filters in place with them
        /// (scripts\direct_apps.ps1, elevated). The list goes through a file the script reads.
        /// </summary>
        public void SetDirectApps(IWin32Window owner, List<string> list)
        {
            string file = Path.Combine(Paths.DataDir, "direct-apps-request.txt");
            try { File.WriteAllLines(file, list, new UTF8Encoding(false)); }
            catch (Exception e)
            {
                Dialog.Show(owner, L.T("无法保存程序列表：", "Could not save the program list: ") + e.Message, "ClashGuard");
                return;
            }
            RunAction(ScriptAction.DirectApps(file), owner);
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
            else if (l != null && l.Deployed && l.Paused) ResumeProtection(owner);
            else TurnOn(owner);
        }

        /// <summary>
        /// 暂停保护: after a confirmation, removes the filters for <paramref name="minutes"/>; the
        /// SYSTEM watchdog puts them back then, whether or not ClashGuard is still running.
        /// </summary>
        public void PauseProtection(IWin32Window owner, int minutes)
        {
            string d = ScriptAction.Duration(minutes), at = DateTime.Now.AddMinutes(minutes).ToString("HH:mm");
            DialogResult r = Dialog.Show(owner,
                L.T("暂停 " + d + "，约 " + at + " 自动恢复：\n\n" +
                    L.T("• 暂停期间，代理一旦断开，所有程序都会直接使用你的真实 IP 联网。\n", "• While paused, every program uses your real IP as soon as the proxy drops.\n") +
                    L.T("• 到时间后由系统的自愈任务恢复保护，即使 ClashGuard 已退出或电脑重启过也会恢复。\n", "• When the time is up, the system watchdog task turns protection back on, even if ClashGuard was closed or the PC restarted.\n") +
                    L.T("• 需要提前结束时，点击「立即恢复」即可。\n\n", "• To end it early, click Resume now.\n\n") +
                    L.T("接下来会弹出管理员确认（UAC）。", "Windows asks for administrator approval (UAC) next."),
                    "Pause for " + d + ", until about " + at + ":\n\n" +
                    "• While paused, every program uses your real IP as soon as the proxy drops.\n" +
                    "• The system watchdog task turns protection back on by then, even if ClashGuard has quit or the PC has restarted.\n" +
                    "• To end the pause early, click Resume now.\n\n" +
                    "An administrator prompt (UAC) comes next."),
                L.T("ClashGuard · 暂停断网保护？", "ClashGuard · Pause protection?"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2, L.T("暂停 " + d, "Pause " + d), L.T("取消", "Cancel"));
            if (r == DialogResult.Yes) RunAction(ScriptAction.Pause(minutes), owner);
        }

        /// <summary>立即恢复: ends a pause now.</summary>
        public void ResumeProtection(IWin32Window owner)
        {
            RunAction(ScriptAction.Resume(), owner);
        }

        /// <summary>
        /// Asks before turning protection off: once UAC is accepted the script cannot be
        /// stopped midway (it is rewriting the firewall). "No" is the default button.
        /// </summary>
        public bool ConfirmOff(IWin32Window owner)
        {
            DialogResult r = Dialog.Show(owner,
                L.T("关闭后，代理一旦断开，所有程序都会直接使用你的真实 IP 联网，不再自动断网。\n\n", "Once it is off, every program uses your real IP as soon as the proxy drops, and the network is no longer cut.\n\n") +
                L.T("• 接下来会弹出管理员确认（UAC），选择「是」后立即执行，中途不能停止。\n", "• Windows asks for administrator approval (UAC) next; after Yes it runs at once and cannot be stopped.\n") +
                L.T("• 如果是误操作，执行页面中有「重新开启保护」，约 1-2 分钟即可恢复。\n\n", "• If this is a mistake, the run page has Turn protection back on, which takes about 1-2 minutes.\n\n") +
                L.T("如果只是无法上网，请先打开 Clash Verge 并等待约 1 分钟。", "If you only cannot get online, open Clash Verge first and wait about a minute."),
                L.T("ClashGuard · 确定要关闭断网保护吗？", "ClashGuard · Turn protection off?"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                L.T("关闭保护", "Turn off"), L.T("暂不关闭", "Keep it on"));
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
                L.T("恢复到部署 ClashGuard 之前的状态：\n\n", "Restores the state from before ClashGuard was installed:\n\n") +
                L.T("• 删除 ClashGuard 的过滤规则、自愈任务和直连程序列表（旧版修改过的防火墙设置也一并还原）\n", "• Removes ClashGuard's filters, watchdog tasks and direct program list (and undoes firewall settings changed by old versions)\n") +
                L.T("• Clash Verge 配置恢复为部署前的备份\n", "• Puts back the Clash Verge profile from the backup made before the install\n") +
                L.T("• 部署前使用 v2rayN 的，会切换回 v2rayN\n\n", "• Switches back to v2rayN if it was in use before the install\n\n") +
                L.T("如果只是想临时关闭保护，使用「关闭断网保护」即可。", "To turn protection off for a while, use Turn protection off instead."),
                L.T("ClashGuard · 恢复到部署前？", "ClashGuard · Restore the pre-install state?"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                L.T("恢复到部署前", "Restore"), L.T("取消", "Cancel"));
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
                    Dialog.Show(_form, L.T("上一个操作（", "The previous task (") + _runner.Action.Title + L.T("）尚未结束，请等它完成后再试。", ") has not finished yet. Wait for it, then try again."), "ClashGuard");
                    return false;
                }
                _runner.Close(); // finished: its page makes way for the new run
            }
            if (Restricted)
            {
                string extra = a.Key == "off"
                    ? L.T("\n\n如需尽快恢复网络，请双击桌面上的「ClashGuard 恢复网络」，它不受此限制。", "\n\nTo get the network back quickly, double-click \"ClashGuard 恢复网络\" on the Desktop; it is not restricted.")
                    : "";
                DialogResult r = Dialog.Show(owner,
                    RestrictedText + L.T("\n\n此时执行「", "\n\nRunning \"") + a.Title + L.T("」很可能被拦截，或只完成一部分。", "\" now will likely be blocked, or only partly done.") + extra + L.T("\n\n仍要继续吗？", "\n\nGo on anyway?"),
                    "ClashGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2, L.T("仍要继续", "Go on"), L.T("取消", "Cancel"));
                if (r != DialogResult.Yes) return false;
            }
            _runner = new RunnerForm(a);
            _runner.ExportDiagnostics = () => ExportDiagnostics(_form);
            if (a.Key == "off")
            {
                // Undo for a misclick: offered once protection is off.
                _runner.FollowUpText = L.T("重新开启保护", "Turn protection back on");
                _runner.FollowUp = () => TurnOn(null);
            }
            else if (a.Key == "pause")
            {
                _runner.FollowUpText = L.T("立即恢复", "Resume now");
                _runner.FollowUp = () => ResumeProtection(null);
            }
            _runner.Finished += r =>
            {
                if (a.Key == "harden" || a.Key == "on") FolderAcl.Forget(); // deploy.ps1 tightens the folder too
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

        /// <summary>
        /// 设置 → 收紧权限: only administrators, SYSTEM and this user may change the program folder
        /// (scripts\harden_appdir.ps1, elevated).
        /// </summary>
        public void HardenFolder(IWin32Window owner)
        {
            string dir = FolderAcl.ReleaseDir;
            if (dir == null) return;
            DialogResult r = Dialog.Show(owner,
                L.T("将把程序文件夹的权限改为：\n\n", "The program folder's permissions become:\n\n") +
                L.T("• 管理员和系统：完全控制\n", "• Administrators and SYSTEM: full control\n") +
                L.T("• 你的账户（", "• Your account (") + Environment.UserName + L.T("）：可以修改\n", "): change\n") +
                L.T("• 其他账户：只能读取和运行\n\n", "• Other accounts: read and run only\n\n") +
                dir + "\n\n" +
                L.T("日常使用和自动更新不受影响。接下来会弹出管理员确认（UAC）。", "Everyday use and automatic updates are not affected. Windows asks for administrator approval (UAC) next."),
                L.T("ClashGuard · 收紧程序文件夹权限？", "ClashGuard · Tighten the program folder's permissions?"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1,
                L.T("收紧权限", "Tighten"), L.T("取消", "Cancel"));
            if (r == DialogResult.Yes) RunAction(ScriptAction.HardenFolder(dir), owner);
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
                Dialog.Show(L.T("未找到 Clash Verge。", "Clash Verge was not found."), "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
            catch (Exception e) { Dialog.Show(L.T("设置失败：", "Could not save the setting: ") + e.Message, "ClashGuard"); }
        }

        public void CreateShortcut(bool interactive)
        {
            if (!File.Exists(Paths.OffScript))
            {
                if (interactive)
                    Dialog.Show(L.T("尚未部署 ClashGuard（未找到 ", "ClashGuard is not installed yet (") + Paths.OffScript + L.T("），请在部署后再创建。", " not found). Create it after the install."), "ClashGuard",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                Shell.CreateEmergencyShortcut();
                App.Log("emergency shortcut " + Shell.EmergencyShortcutPath);
                if (interactive)
                    Dialog.Show(L.T("已在桌面创建「ClashGuard 恢复网络」。\n无法上网且托盘程序无法打开时，双击它并在管理员确认中选择「是」。", "\"ClashGuard 恢复网络\" is on the Desktop.\nIf you cannot get online and the tray program will not open, double-click it and choose Yes when Windows asks for approval."),
                        "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception e)
            {
                App.Log("shortcut: " + e);
                if (interactive) Dialog.Show(L.T("创建失败：", "Could not create it: ") + e.Message, "ClashGuard");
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
            catch (Exception e) { Dialog.Show(L.T("设置失败：", "Could not save the setting: ") + e.Message, "ClashGuard"); }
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
                    Balloon(10000, L.T("ClashGuard 有新版本 ", "A new ClashGuard is out: ") + _update.Tag,
                        L.T("右键托盘图标选择「更新到 ", "Right-click the tray icon and choose \"Update to ") + _update.Tag + L.T("」，或在主界面左侧栏点击「更新」。", "\", or click Update in the main window's sidebar."), ToolTipIcon.Info);
                return;
            }
            if (err != null)
            {
                if (Dialog.Show(owner, Updater.Explain(err) + L.T("。\n\n也可以打开发布页，手动下载新版并解压覆盖。", ".\n\nYou can also open the release page, download the new version and unpack it over the old one."), L.T("ClashGuard · 检查更新失败", "ClashGuard · Update check failed"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2, L.T("打开发布页", "Open release page"), L.T("关闭", "Close")) == DialogResult.Yes)
                    Shell.Open(Updater.ReleasesPage);
                return;
            }
            if (_update == null)
                Dialog.Show(owner, L.T("当前版本 ", "This version, ") + App.Version + L.T(" 已是 GitHub 上的最新版本。", ", is the latest on GitHub."), L.T("ClashGuard · 已是最新版本", "ClashGuard · Up to date"),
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
                Dialog.Show(owner, L.T("上一个操作（", "The previous task (") + _runner.Action.Title + L.T("）尚未结束，请等它完成后再更新。", ") has not finished yet. Wait for it, then update."), "ClashGuard");
                return;
            }
            string why = Updater.CannotReplace();
            if (why != null)
            {
                if (Dialog.Show(owner, why, L.T("ClashGuard · 无法自动更新", "ClashGuard · Cannot update automatically"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2, L.T("打开发布页", "Open release page"), L.T("关闭", "Close")) == DialogResult.Yes)
                    Shell.Open(r.Page);
                return;
            }
            string notes = Updater.Summary(r);
            DialogResult go = Dialog.Show(owner,
                L.T("当前版本为 ", "This version is ") + App.Version + L.T("。", ". ") + (notes.Length > 0 ? L.T("本次更新内容：\n", "What is new:\n") + notes : L.T("更新内容见 GitHub 发布页。", "See the GitHub release page for what is new.")) + "\n\n" +
                L.T("将从 GitHub 下载新版本，核对发布者的签名后替换程序文件夹中的文件，并自动重新启动 ClashGuard，约需半分钟。期间断网保护持续有效，节点和设置均会保留。", "The new version is downloaded from GitHub, its publisher signature checked, the program folder's files replaced, and ClashGuard restarted; about half a minute. Protection stays on throughout, and nodes and settings are kept."),
                L.T("ClashGuard · 更新到 ", "ClashGuard · Update to ") + r.Tag + L.T("？", "?"), MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1,
                L.T("下载并更新", "Download and update"), L.T("稍后再说", "Later"));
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
                    if (Dialog.Show(owner, (f.Error == null ? L.T("未知错误", "Unknown error") : Updater.Explain(f.Error)) + L.T("。\n\n可以再次尝试更新，或打开发布页手动下载新版本并解压覆盖。", ".\n\nTry the update again, or open the release page, download the new version and unpack it over the old one."),
                            L.T("ClashGuard · 更新失败", "ClashGuard · Update failed"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                            L.T("打开发布页", "Open release page"), L.T("关闭", "Close")) == DialogResult.Yes)
                        Shell.Open(r.Page);
                }
            }
            catch (Exception e)
            {
                App.Log("update: " + e);
                Dialog.Show(owner, e.Message, L.T("ClashGuard · 更新失败", "ClashGuard · Update failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { _updateBusy = false; }
        }

        protected override void ExitThreadCore()
        {
            if (_runner != null && !_runner.IsDisposed && _runner.Busy)
            {
                Dialog.Show(L.T("仍有脚本正在运行，请等它结束后再退出。", "A script is still running. Wait for it to finish, then quit."), "ClashGuard");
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
