using System;
using System.Drawing;
using System.IO;
using System.Net.NetworkInformation;
using System.Threading;
using System.Windows.Forms;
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

        readonly Control _ui; // marshals background results onto the UI thread
        readonly NotifyIcon _tray;
        readonly ContextMenuStrip _menu, _more;
        readonly ToolStripMenuItem _miHeadline, _miToggle, _miRestore, _miAcceptance, _miAutostart, _miRestore2, _miAutostart2,
                                   _miIpAlert, _miIpAlert2;
        readonly Timer _timer;
        readonly EventWaitHandle _showSignal;
        RegisteredWaitHandle _showWait;
        StatusForm _form;
        RunnerForm _runner;

        LocalState _local;
        ExitState _exits;
        Verdict _verdict = new Verdict { State = Overall.Checking, Severity = Severity.Neutral, Headline = "正在检查…" };
        int _overseasFailStreak;
        DateTime _lastExitCheck = DateTime.MinValue;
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
            _menu.Items.Add(new ToolStripSeparator());
            _miToggle = Item("关闭断网保护（临时）", Theme.GlyphPower, () => ToggleProtection(null));
            _menu.Items.Add(_miToggle);
            _miAcceptance = Item("运行验收 1-8", Theme.GlyphTasks, () => RunAcceptance(null));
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
            sub.DropDownItems.Add(Item("关于 ClashGuard " + App.Version, Theme.GlyphInfo, () => Shell.Open(Paths.RepoUrl)));
            _menu.Items.Add(sub);
            _menu.Items.Add(Item("断网了怎么办？", Theme.GlyphHelp, () => ShowOfflineHelp(null)));
            _menu.Items.Add(Item("退出 ClashGuard", Theme.GlyphCancel, ExitThread));
            foreach (ToolStripItem it in _menu.Items) MenuRenderer.Item(it);
            _menu.Opening += (s, e) => UpdateMenu();

            // The main panel's 更多 button: what has no tile there.
            _more = new ContextMenuStrip();
            MenuRenderer.Apply(_more);
            _miRestore2 = Item("恢复到部署前…", Theme.GlyphUndo, () => ConfirmRestore(_form));
            _more.Items.Add(_miRestore2);
            _more.Items.Add(new ToolStripSeparator());
            _miAutostart2 = Item("开机自动启动", '\0', ToggleAutostart);
            _more.Items.Add(_miAutostart2);
            _miIpAlert2 = Item("海外出口 IP 变了就提醒", '\0', ToggleIpAlert);
            _more.Items.Add(_miIpAlert2);
            _more.Items.Add(Item("在桌面创建「恢复网络」快捷方式", Theme.GlyphLink, () => CreateShortcut(true)));
            _more.Items.Add(Item("关于 ClashGuard " + App.Version, Theme.GlyphInfo, () => Shell.Open(Paths.RepoUrl)));
            _more.Items.Add(new ToolStripSeparator());
            _more.Items.Add(Item("退出 ClashGuard", Theme.GlyphCancel, ExitThread));
            foreach (ToolStripItem it in _more.Items) MenuRenderer.Item(it);
            _more.Opening += (s, e) => UpdateMenu();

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

            _showSignal = showSignal;
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal,
                (o, timedOut) => Post(ShowStatus), null, Timeout.Infinite, false);

            Shell.RefreshAutostartPath();
            if (firstRun) FirstRun();
            Tick(true);
        }

        void FirstRun()
        {
            try { Shell.SetAutostart(true); } catch (Exception e) { App.Log("autostart: " + e.Message); }
            if (File.Exists(Paths.OffScript) && !File.Exists(Shell.EmergencyShortcutPath)) CreateShortcut(false);
            _tray.ShowBalloonTip(8000, "ClashGuard 已在右下角运行",
                "盾牌颜色就是状态：绿=保护中，橙=需要注意，红=有问题。单击看详情，右键看菜单。", ToolTipIcon.Info);
            // Fresh machine: go straight into the wizard.
            if (!File.Exists(Paths.OffScript)) Post(ShowWizard);
        }

        void Post(Action a)
        {
            try { if (!_ui.IsDisposed) _ui.BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        void OnNetworkChanged(object sender, EventArgs e)
        {
            // TUN up/down shows up here; re-check soon, including exits.
            Post(() =>
            {
                _lastExitCheck = DateTime.MinValue;
                var t = new Timer { Interval = 3000 };
                t.Tick += (s, a) => { t.Stop(); t.Dispose(); Tick(false); };
                t.Start();
            });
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
                if (_form != null && _form.Visible) Render();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    ExitState x = null;
                    try { x = Probe.Exits(); }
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

        void ToggleIpAlert()
        {
            try
            {
                if (IpAlertEnabled) File.WriteAllText(IpAlertOffPath, "");
                else File.Delete(IpAlertOffPath);
            }
            catch (Exception e) { MessageBox.Show("设置失败：" + e.Message, "ClashGuard"); }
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
            if (ev != ExitEvent.Changed || !IpAlertEnabled) return;
            string from = Where(_watch.PrevIp, _watch.PrevCountry), to = Where(_watch.LastIp, _watch.LastCountry);
            _exitNotice = DateTime.Now.ToString("HH:mm") + " 海外出口 IP 变了：" + from + " → " + to + "\n" +
                          "不是你切换的话，先别登录重要账号：可能是住宅服务商换了 IP，或者在 Clash Verge 里选了别的节点。";
            _tray.ShowBalloonTip(10000, "海外出口 IP 变了", from + " → " + to + "\n不是你切换的话，先别登录重要账号，打开主界面看看。", ToolTipIcon.Warning);
        }

        void OnExits(ExitState x)
        {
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
            return c == Icons.Gray ? SystemColors.ControlText : c;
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
            bool on = deployed && !l.OffFlag && l.FirewallBlock;
            _miHeadline.Text = _verdict.Headline;
            Image old = _miHeadline.Image;
            _miHeadline.Image = BitmapFor(_verdict, Ui.Px(16));
            if (old != null) old.Dispose();
            // One item: off while protected, on otherwise (on a fresh machine it opens the wizard).
            _miToggle.Text = on ? "关闭断网保护（临时）…" : deployed ? "开启断网保护" : "开始部署…";
            _miToggle.Enabled = on ? deployed : Paths.ScriptsDir != null;
            _miRestore.Enabled = _miRestore2.Enabled = l != null && l.RestoreAvailable;
            _miAcceptance.Enabled = Paths.ScriptsDir != null;
            bool auto = false;
            try { auto = Shell.AutostartEnabled; } catch { }
            _miAutostart.Checked = _miAutostart2.Checked = auto;
            _miIpAlert.Checked = _miIpAlert2.Checked = IpAlertEnabled;
        }

        public void RunAcceptance(IWin32Window owner)
        {
            RunAction(ScriptAction.Acceptance(), owner);
        }

        public void ShowStatus()
        {
            if (_form == null || _form.IsDisposed)
            {
                _form = new StatusForm(this);
            }
            Render();
            if (!_form.Visible)
            {
                _form.Show();
                _form.PlaceNearTray();
            }
            if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
            _form.Activate();
        }

        public LocalState Local { get { return _local; } }

        /// <summary>
        /// The main panel's 更多 menu: what has no tile there. Windows 11 hides new tray
        /// icons under "^", so many people only ever see the panel.
        /// </summary>
        public void ShowMoreMenu(Control anchor)
        {
            _more.Show(anchor, new Point(0, anchor.Height));
        }

        public void ToggleProtection(IWin32Window owner)
        {
            LocalState l = _local;
            bool on = l != null && l.Deployed && !l.OffFlag && l.FirewallBlock;
            if (on) TurnOff(owner);
            else TurnOn(owner);
        }

        /// <summary>
        /// Asks before turning protection off: once UAC is accepted the script cannot be
        /// stopped midway (it is rewriting the firewall). "No" is the default button.
        /// </summary>
        public bool ConfirmOff(IWin32Window owner)
        {
            DialogResult r = MessageBox.Show(owner,
                "确定要关闭断网保护吗？\n\n" +
                "关闭以后，代理一旦断开，所有程序会直接用你的真实 IP 上网，不会再自动断网。\n\n" +
                "• 接下来会弹管理员确认（UAC），点「是」后马上开始执行，中途不能停。\n" +
                "• 关完如果发现点错了，执行窗口里有「重新开启保护」，大约 1-2 分钟恢复。\n\n" +
                "只是上不了网的话，先试试打开 Clash Verge 等 1 分钟。",
                "ClashGuard · ⚠ 关闭断网保护", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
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

        WizardForm _wizard;

        public void ShowWizard()
        {
            if (_wizard == null || _wizard.IsDisposed)
            {
                _wizard = new WizardForm(this);
                _wizard.FormClosed += (s, e) => { _wizard = null; RefreshNow(); };
                _wizard.Show();
            }
            if (_wizard.WindowState == FormWindowState.Minimized) _wizard.WindowState = FormWindowState.Normal;
            _wizard.Activate();
        }

        NodesForm _nodes;

        public void ShowNodes()
        {
            if (_nodes == null || _nodes.IsDisposed)
            {
                string err;
                string path = ProfileEditor.CurrentProfilePath(out err);
                if (path == null)
                {
                    MessageBox.Show(err, "ClashGuard · 管理节点", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                _nodes = new NodesForm(this, path);
                _nodes.FormClosed += (s, e) => { _nodes = null; RefreshNow(); };
                _nodes.Show();
            }
            if (_nodes.WindowState == FormWindowState.Minimized) _nodes.WindowState = FormWindowState.Normal;
            _nodes.Activate();
        }

        void ConfirmRestore(IWin32Window owner)
        {
            DialogResult r = MessageBox.Show(owner,
                "恢复到部署 ClashGuard 之前的状态：\n\n" +
                "• 防火墙恢复原样，删除 ClashGuard 的规则和自愈任务\n" +
                "• Clash Verge 配置恢复成部署前的备份\n" +
                "• 原来用 v2rayN 的，会切回 v2rayN\n\n" +
                "只是想临时关掉保护的话，用「关闭断网保护」就够了。\n\n确定要恢复吗？",
                "ClashGuard · 恢复到部署前", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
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
                _runner.Activate();
                MessageBox.Show(owner, "还有一个操作没结束（" + _runner.Text + "），等它跑完再试。", "ClashGuard");
                return false;
            }
            if (Restricted)
            {
                string extra = a.Key == "off"
                    ? "\n\n急着恢复网络的话，双击桌面上的「ClashGuard 恢复网络」，它不受这个限制。"
                    : "";
                DialogResult r = MessageBox.Show(owner,
                    RestrictedText + "\n\n现在执行「" + a.Title + "」很可能被拦，或者只做一半。" + extra + "\n\n仍要继续吗？",
                    "ClashGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (r != DialogResult.Yes) return false;
            }
            _runner = new RunnerForm(a);
            _runner.ExportDiagnostics = () => ExportDiagnostics(_runner);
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
            _runner.FormClosed += (s, e) => { _runner = null; RefreshNow(); };
            _runner.Show();
            return true;
        }

        public void ExportDiagnostics(IWin32Window owner)
        {
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                string zip = Diagnostics.Export(_local, _exits, _verdict);
                App.Log("diagnostics " + zip);
                MessageBox.Show(owner,
                    "诊断包已保存到桌面：\n" + Path.GetFileName(zip) + "\n\n" +
                    "里面不含节点配置；密码、节点地址、用户名已替换，公网 IP 只保留前两段。\n" +
                    "发给别人前可以先解压看一眼。提问请到 GitHub Issues。",
                    "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
                Shell.RevealInExplorer(zip);
            }
            catch (Exception e)
            {
                App.Log("diagnostics failed: " + e);
                MessageBox.Show(owner, "导出失败：" + e.Message, "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor.Current = Cursors.Default;
            }
        }

        public void ShowOfflineHelp(IWin32Window owner)
        {
            bool canOff = _local != null && _local.Deployed && !_local.OffFlag;
            string text =
                "开着 ClashGuard 后完全上不了网，按顺序试：\n\n" +
                "1. 打开 Clash Verge，等 1 分钟。代理恢复后网络会自己回来。\n" +
                "2. 还不行：关闭断网保护（会弹管理员确认，点「是」）。防火墙会恢复成部署前的样子。\n" +
                "3. 这个托盘程序打不开时：双击桌面上的「ClashGuard 恢复网络」，在弹窗里点「是」。\n" +
                "4. 都不行：照着 docs\\emergency.md 的手动步骤做，可以先用手机热点查资料。\n";
            if (canOff)
            {
                DialogResult r = MessageBox.Show(owner, text + "\n现在就关闭断网保护吗？", "ClashGuard · 断网了怎么办",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (r == DialogResult.Yes) RunAction(ScriptAction.Off(), owner);
            }
            else
            {
                MessageBox.Show(owner, text, "ClashGuard · 断网了怎么办", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        public void OpenClashVerge()
        {
            string exe = Paths.FindClashVergeExe();
            if (exe == null)
            {
                MessageBox.Show("没找到 Clash Verge。", "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Shell.Open(exe);
        }

        void ToggleAutostart()
        {
            try { Shell.SetAutostart(!Shell.AutostartEnabled); }
            catch (Exception e) { MessageBox.Show("设置失败：" + e.Message, "ClashGuard"); }
        }

        void CreateShortcut(bool interactive)
        {
            if (!File.Exists(Paths.OffScript))
            {
                if (interactive)
                    MessageBox.Show("还没部署 ClashGuard（找不到 " + Paths.OffScript + "），部署后再创建。", "ClashGuard",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                Shell.CreateEmergencyShortcut();
                App.Log("emergency shortcut " + Shell.EmergencyShortcutPath);
                if (interactive)
                    MessageBox.Show("已在桌面创建「ClashGuard 恢复网络」。\n断网且托盘打不开时双击它，在管理员确认里点「是」。",
                        "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception e)
            {
                App.Log("shortcut: " + e);
                if (interactive) MessageBox.Show("创建失败：" + e.Message, "ClashGuard");
            }
        }

        protected override void ExitThreadCore()
        {
            if (_runner != null && !_runner.IsDisposed)
            {
                MessageBox.Show("还有脚本在运行，等它结束再退出。", "ClashGuard");
                return;
            }
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            if (_showWait != null) _showWait.Unregister(null);
            _timer.Stop();
            _tray.Visible = false;
            _tray.Dispose();
            if (_form != null) _form.Dispose();
            if (_wizard != null) _wizard.Dispose();
            _ui.Dispose();
            base.ExitThreadCore();
        }
    }
}
