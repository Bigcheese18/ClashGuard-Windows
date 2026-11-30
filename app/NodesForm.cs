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
    /// Add / remove jump nodes, switch the residential exit, and list the other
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
        readonly List<string> _addedJumps = new List<string>();

        readonly Label _lbInfo, _lbStatus;
        readonly FlowLayoutPanel _body;
        readonly Control _jumpListRow;
        readonly ListBox _lstJumps, _lstRoutes;
        readonly TextBox _tbJump, _tbExit, _tbRoute;
        readonly Label _hintJump, _hintExit, _hintRoute, _lbExit, _lbRouteHelp, _lbJumpHelp, _lbJumpAdd;
        readonly Button _btnRemoveJump, _btnToDirect, _btnAddJump, _btnExit, _btnRemoveRoute, _btnAddRoute, _btnSave, _btnUndo, _btnClose;

        public NodesForm(TrayApp app, string profilePath)
        {
            _app = app;
            _preview = app == null;
            _path = profilePath;
            Text = "ClashGuard · 管理节点" + (_preview ? "（预览，不会写入）" : "");
            Font = Ui.Font;
            Icon = Icons.Get(Icons.Brand, Glyph.Check, 32);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = Ui.Size(680, 780);
            MinimumSize = Ui.Size(560, 480);

            var header = new Panel { Dock = DockStyle.Top, Height = Ui.Px(78), BackColor = SystemColors.Window };
            header.Controls.Add(new Label { Text = "管理节点", AutoSize = true, Font = Ui.Big, Location = new Point(Ui.Px(18), Ui.Px(10)) });
            _lbInfo = new Label
            {
                AutoSize = true, MaximumSize = new Size(Ui.Px(640), 0), ForeColor = SystemColors.GrayText,
                Location = new Point(Ui.Px(20), Ui.Px(40)),
            };
            header.Controls.Add(_lbInfo);

            _body = new RepaintingFlowPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
                Padding = Ui.Pad(18, 8, 18, 6),
            };

            // jumps (chain mode), or the way to switch to chain (direct mode)
            var jump = Section();
            jump.Controls.Add(Heading("跳板节点"));
            _lbJumpHelp = Para("", true);
            jump.Controls.Add(_lbJumpHelp);
            _lstJumps = List();
            jump.Controls.Add(_lstJumps);
            _btnRemoveJump = Btn("删除选中的跳板", (s, e) => RemoveJump());
            _btnToDirect = Btn("不用跳板，改成直连…", (s, e) => ToDirect());
            _jumpListRow = Row(_btnRemoveJump, _btnToDirect);
            jump.Controls.Add(_jumpListRow);
            _lbJumpAdd = Para("");
            jump.Controls.Add(_lbJumpAdd);
            _tbJump = Input();
            _btnAddJump = Btn("添加", (s, e) => AddJump());
            jump.Controls.Add(Row(_tbJump, _btnAddJump));
            _hintJump = Hint();
            jump.Controls.Add(_hintJump);
            _body.Controls.Add(jump);

            // exit
            var exit = Section();
            exit.Controls.Add(Heading("住宅出口"));
            exit.Controls.Add(Para("除了国内网站，所有流量都从这个住宅 IP 出去。", true));
            _lbExit = new Label { AutoSize = true, MaximumSize = new Size(Ui.Px(620), 0), Font = Ui.Bold, Margin = Ui.Pad(0, 2, 0, 8) };
            exit.Controls.Add(_lbExit);
            exit.Controls.Add(Para("换成新的住宅：host:端口:用户名:密码，或 socks5://用户名:密码@host:端口"));
            _tbExit = Input();
            _btnExit = Btn("更换", (s, e) => ReplaceExit());
            exit.Controls.Add(Row(_tbExit, _btnExit));
            _hintExit = Hint();
            exit.Controls.Add(_hintExit);
            _body.Controls.Add(exit);

            // routes
            var routes = Section();
            routes.Controls.Add(Heading("指纹浏览器用的住宅"));
            _lbRouteHelp = Para("", true);
            routes.Controls.Add(_lbRouteHelp);
            _lstRoutes = List();
            routes.Controls.Add(_lstRoutes);
            _btnRemoveRoute = Btn("删除选中的地址", (s, e) => RemoveRoute());
            routes.Controls.Add(Row(_btnRemoveRoute));
            routes.Controls.Add(Para("添加：住宅的 IP 或域名（直接粘贴 host:端口:用户名:密码 也行，只取地址，账号密码不会保存）"));
            _tbRoute = Input();
            _btnAddRoute = Btn("添加", (s, e) => AddRoute());
            routes.Controls.Add(Row(_tbRoute, _btnAddRoute));
            _hintRoute = Hint();
            routes.Controls.Add(_hintRoute);
            _body.Controls.Add(routes);

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = Ui.Px(150), Padding = Ui.Pad(18, 6, 10, 8) };
            _lbStatus = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = Ui.Px(40) };
            _btnClose = Btn("关闭", (s, e) => Close());
            _btnSave = Btn("保存并生效", (s, e) => Save());
            _btnSave.Font = Ui.Bold;
            _btnUndo = Btn("撤销改动", (s, e) => Undo());
            bar.Controls.Add(_btnClose);
            bar.Controls.Add(_btnSave);
            bar.Controls.Add(_btnUndo);
            bottom.Controls.Add(_lbStatus);
            bottom.Controls.Add(bar);

            Controls.Add(_body);
            Controls.Add(header);
            Controls.Add(bottom);

            _tbJump.TextChanged += (s, e) => PreviewJump();
            _tbExit.TextChanged += (s, e) => PreviewExit();
            _tbRoute.TextChanged += (s, e) => PreviewRoute();
            _tbJump.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; AddJump(); } };
            _tbExit.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ReplaceExit(); } };
            _tbRoute.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; AddRoute(); } };
            _lstJumps.SelectedIndexChanged += (s, e) => UpdateButtons();
            _lstRoutes.SelectedIndexChanged += (s, e) => UpdateButtons();

            Reload();
        }

        // ------------------------------------------------------------ layout helpers

        FlowLayoutPanel Section()
        {
            return new FlowLayoutPanel
            {
                AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Ui.Pad(0, 0, 0, 14),
            };
        }

        static Label Heading(string text)
        {
            return new Label { Text = text, AutoSize = true, Font = Ui.Bold, Margin = Ui.Pad(0, 4, 0, 2) };
        }

        static Label Para(string text, bool gray = false)
        {
            return new Label
            {
                Text = text, AutoSize = true, MaximumSize = new Size(Ui.Px(620), 0), Margin = Ui.Pad(0, 2, 0, 6),
                ForeColor = gray ? SystemColors.GrayText : SystemColors.ControlText,
            };
        }

        static Label Hint()
        {
            return new Label { AutoSize = true, MaximumSize = new Size(Ui.Px(620), 0), Margin = Ui.Pad(0, 0, 0, 4), ForeColor = SystemColors.GrayText };
        }

        static ListBox List()
        {
            return new ListBox { Width = Ui.Px(620), Height = Ui.Px(96), IntegralHeight = false, Margin = Ui.Pad(0, 2, 0, 4), HorizontalScrollbar = true };
        }

        static TextBox Input()
        {
            return new TextBox { Width = Ui.Px(530), Margin = Ui.Pad(0, 0, 6, 0), Font = new Font("Consolas", 9.5f) };
        }

        static Button Btn(string text, EventHandler click)
        {
            var b = new Button { Text = text, AutoSize = true, Margin = Ui.Pad(0, 0, 6, 0) };
            b.Click += click;
            return b;
        }

        static FlowLayoutPanel Row(params Control[] cs)
        {
            var r = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Ui.Pad(0, 0, 0, 4) };
            foreach (Control c in cs) r.Controls.Add(c);
            return r;
        }

        static void SetHint(Label l, bool? ok, string text)
        {
            l.Text = text.Length == 0 ? "" : (ok == true ? "✓  " : ok == false ? "✗  " : "") + text;
            l.ForeColor = ok == true ? Icons.Green : ok == false ? Icons.Red : SystemColors.GrayText;
        }

        // ------------------------------------------------------------ state

        void Reload()
        {
            _addedJumps.Clear();
            try { _ed = ProfileEditor.Load(_path); }
            catch (Exception e)
            {
                _ed = null;
                _lbInfo.Text = "读不了配置文件：" + e.Message;
            }
            SetHint(_hintJump, null, "");
            SetHint(_hintExit, null, "");
            SetHint(_hintRoute, null, "");
            Render();
        }

        void Render()
        {
            bool ok = _ed != null && _ed.Problem == null;
            if (_ed != null)
            {
                _lbInfo.Text = _ed.Problem != null
                    ? "这个配置没法在这里改：" + _ed.Problem + "\n（" + Path.GetFileName(_path) + "）"
                    : "配置：" + Path.GetFileName(_path) + " · " + (_ed.Chain ? "链式代理" : "直连") +
                      "。改完点「保存并生效」：先用内核校验，再让 Clash Verge 自动重启加载；断网保护全程开着，不用关。";
                _lbInfo.ForeColor = _ed.Problem != null ? Icons.Red : SystemColors.GrayText;
            }
            _body.Enabled = ok;

            bool chain = ok && _ed.Chain;
            bool direct = ok && !_ed.Chain;
            _lstJumps.Visible = !direct;
            _jumpListRow.Visible = !direct;

            _lstJumps.BeginUpdate();
            _lstJumps.Items.Clear();
            if (chain) foreach (JumpEntry j in _ed.Jumps) _lstJumps.Items.Add(j);
            _lstJumps.EndUpdate();
            if (direct)
            {
                _lbJumpHelp.Text = "现在是直连：本机直接连住宅，没有跳板。\n想改成链式代理（本机 → 跳板 → 住宅：住宅服务商看不到你的真实 IP，本地网络也只看到你在连跳板），" +
                    "在下面粘贴一个跳板的分享链接，点「改成链式代理」，再点「保存并生效」。以后还可以继续加跳板。";
                _lbJumpHelp.ForeColor = SystemColors.GrayText;
                _lbJumpAdd.Text = "跳板分享链接（hysteria2://、vless://、trojan://、ss://、vmess://）";
                _btnAddJump.Text = "改成链式代理";
            }
            else
            {
                _lbJumpHelp.Text = !ok ? "" : _ed.JumpProblem ?? "海外流量先到跳板，再从住宅出去。用哪个跳板，在 Clash Verge「代理」页的「" +
                    _ed.JumpGroup + "」组里选；新加的跳板保存后可以在那里切换。";
                _lbJumpHelp.ForeColor = ok && _ed.JumpProblem != null ? Icons.Red : SystemColors.GrayText;
                _lbJumpAdd.Text = "添加：粘贴分享链接（hysteria2://、vless://、trojan://、ss://、vmess://）";
                _btnAddJump.Text = "添加";
            }

            _lbExit.Text = ok
                ? "SOCKS5 · " + _ed.ExitHost + ":" + _ed.ExitPort + (string.IsNullOrEmpty(_ed.ExitUser) ? " · 无账号" : " · 账号 " + _ed.ExitUser)
                : "";

            _lstRoutes.BeginUpdate();
            _lstRoutes.Items.Clear();
            if (ok) foreach (RouteEntry r in _ed.Routes) _lstRoutes.Items.Add(r);
            _lstRoutes.EndUpdate();
            _lbRouteHelp.Text = chain
                ? "在 AdsPower 等浏览器里直接填了住宅代理的，要把那个住宅的地址加在这里：浏览器连它时会先经过跳板。不加的话，那个浏览器的代理连不上。换住宅出口后，旧地址会留在这里，不用了再删。"
                : "在 AdsPower 等浏览器里直接填了住宅代理的，要把那个住宅的地址加在这里：浏览器会直接连它，而不是绕进系统的住宅出口。";

            if (_ed != null && _ed.Dirty)
            {
                _lbStatus.ForeColor = SystemColors.ControlText;
                _lbStatus.Text = "待保存（还没写进配置）：\n• " + string.Join("\n• ", _ed.Changes);
            }
            else if (!_busy)
            {
                _lbStatus.ForeColor = SystemColors.GrayText;
                _lbStatus.Text = ok ? "没有改动。" : "";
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
            var r = _lstRoutes.SelectedItem as RouteEntry;
            _btnRemoveJump.Enabled = jumps && j != null && !j.Dead;
            _btnToDirect.Enabled = jumps;
            _btnAddJump.Enabled = jumps || (ok && !_ed.Chain);
            _tbJump.Enabled = _btnAddJump.Enabled;
            _btnExit.Enabled = ok;
            _btnRemoveRoute.Enabled = ok && r != null && !r.IsExit;
            _btnAddRoute.Enabled = ok;
            _btnSave.Enabled = ok && _ed.Dirty;
            _btnUndo.Enabled = !_busy && _ed != null && _ed.Dirty;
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
                SetHint(_hintJump, true, n.Summary + (n.Name.Length > 0 ? " · " + n.Name : "") + "，点「添加」");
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
                if (toChain) _ed.SwitchToChain(new[] { n });
                else _ed.AddJump(n);
                _addedJumps.Add(n.Name);
                _tbJump.Clear();
                SetHint(_hintJump, true, toChain
                    ? "会改成链式代理，经跳板「" + n.Name + "」连住宅。点下面的「保存并生效」才会写进配置"
                    : "已加入「" + n.Name + "」，点下面的「保存并生效」才会写进配置");
            }
            catch (FormatException e) { SetHint(_hintJump, false, "认不出来：" + e.Message); }
            catch (Exception e) { SetHint(_hintJump, false, e.Message); }
            Render();
        }

        void RemoveJump()
        {
            var j = _lstJumps.SelectedItem as JumpEntry;
            if (j == null) return;
            try
            {
                _ed.RemoveJump(j.Name);
                _addedJumps.Remove(j.Name);
                SetHint(_hintJump, true, "已删除「" + j.Name + "」，点「保存并生效」才会写进配置");
            }
            catch (Exception e) { SetHint(_hintJump, false, e.Message); }
            Render();
        }

        void ToDirect()
        {
            if (!_btnToDirect.Enabled) return;
            DialogResult r = MessageBox.Show(this,
                "改成直连：本机直接连住宅 SOCKS5，不再经过跳板。\n\n" +
                "• 住宅服务商要支持从你这里的网络直接连，否则保存后外网不通（会提示你恢复）\n" +
                "• SOCKS5 不加密：账号密码和访问的域名会明文经过本地网络\n" +
                "• 住宅服务商能看到你的真实 IP；跨境直连也更容易被干扰、断流\n" +
                "• 跳板节点会从配置里删掉，以后改回链式代理要重新粘贴跳板链接（旧配置会自动备份）\n\n" +
                "断网保护全程开着，不会漏出真实 IP。确定改成直连吗？",
                "ClashGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (r != DialogResult.Yes) return;
            try
            {
                _ed.SwitchToDirect();
                _addedJumps.Clear();
                SetHint(_hintJump, true, "会改成直连，点下面的「保存并生效」才会写进配置");
            }
            catch (Exception e) { SetHint(_hintJump, false, e.Message); }
            Render();
        }

        void PreviewExit()
        {
            string t = _tbExit.Text.Trim();
            if (t.Length == 0) { SetHint(_hintExit, null, ""); return; }
            try { SetHint(_hintExit, true, LinkParser.ParseResidential(t).Summary + "，点「更换」"); }
            catch (Exception e) { SetHint(_hintExit, false, "认不出来：" + e.Message); }
        }

        void ReplaceExit()
        {
            if (!_btnExit.Enabled) return;
            try
            {
                Residential r = LinkParser.ParseResidential(_tbExit.Text);
                _ed.ReplaceExit(r);
                _tbExit.Clear();
                SetHint(_hintExit, true, "住宅出口会换成 " + r.Host + ":" + r.Port + "，点「保存并生效」才会写进配置");
            }
            catch (FormatException e) { SetHint(_hintExit, false, "认不出来：" + e.Message); }
            catch (Exception e) { SetHint(_hintExit, false, e.Message); }
            Render();
        }

        void PreviewRoute()
        {
            string t = _tbRoute.Text.Trim();
            if (t.Length == 0) { SetHint(_hintRoute, null, ""); return; }
            try { SetHint(_hintRoute, true, "地址 " + ProfileEditor.RouteHost(t) + "，点「添加」"); }
            catch (Exception e) { SetHint(_hintRoute, false, e.Message); }
        }

        void AddRoute()
        {
            if (!_btnAddRoute.Enabled) return;
            try
            {
                string host = _ed.AddRoute(_tbRoute.Text);
                _tbRoute.Clear();
                SetHint(_hintRoute, true, "已加入 " + host + "，点「保存并生效」才会写进配置");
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
                SetHint(_hintRoute, true, "已删除 " + r.Host + "，点「保存并生效」才会写进配置");
            }
            catch (Exception e) { SetHint(_hintRoute, false, e.Message); }
            Render();
        }

        void Undo()
        {
            Reload();
            _lbStatus.ForeColor = SystemColors.GrayText;
            _lbStatus.Text = "改动已撤销，重新读取了配置文件。";
        }

        // ------------------------------------------------------------ save

        void Status(string text, bool? ok = null)
        {
            _lbStatus.Text = text;
            _lbStatus.ForeColor = ok == true ? Icons.Green : ok == false ? Icons.Red : SystemColors.ControlText;
        }

        void OnUi(Action a)
        {
            try { if (!IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        void SetBusy(bool busy)
        {
            _busy = busy;
            _body.Enabled = !busy && _ed != null && _ed.Problem == null;
            UpdateButtons();
        }

        void Save()
        {
            if (_ed == null || !_ed.Dirty || _busy) return;
            if (_preview)
            {
                MessageBox.Show(this, "预览模式不写入。改动：\n• " + string.Join("\n• ", _ed.Changes), "ClashGuard");
                return;
            }
            if (_ed.ChangedOnDisk())
            {
                MessageBox.Show(this,
                    "配置文件刚刚被别的程序改过（比如在 Clash Verge 里编辑过）。\n为了不把那些改动覆盖掉，这次没有保存。\n\n点「撤销改动」重新读取配置，再改一次。",
                    "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SetBusy(true);
            Status("正在用 Clash Verge 的内核校验新配置…");
            byte[] next = _ed.ToBytes(), prev = _ed.OriginalBytes;
            List<string> needles = _ed.Needles();
            List<string> added = new List<string>(_addedJumps);
            string jumpGroup = _ed.JumpGroup;
            List<string> expectMembers = _ed.Chain ? _ed.Jumps.Select(j => j.Name).ToList() : null;
            bool exitChanged = _ed.Changes.Any(c => c.StartsWith("住宅出口", StringComparison.Ordinal));
            string summary = string.Join("\n• ", _ed.Changes);
            int changeCount = _ed.Changes.Count;

            ThreadPool.QueueUserWorkItem(_ =>
            {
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
                string restartErr = Verge.Restart();
                if (restartErr != null)
                {
                    OnUi(() => Done(false, "配置已写入（旧配置备份在 " + Path.GetFileName(backup) + "），但是：" + restartErr));
                    return;
                }

                // 3. Wait until the regenerated runtime config has the new nodes and the internet works.
                OnUi(() => Status("Clash Verge 已重启，正在等它加载新配置并测试外网（最多 " + WaitSeconds + " 秒）…"));
                Outcome o = WaitLive(t0, needles, jumpGroup, expectMembers);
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
                if (exitChanged)
                {
                    try
                    {
                        ExitState x = Probe.Exits();
                        sb.Append(x.Overseas != null && x.Overseas.Ok
                            ? "\n海外出口：" + x.Overseas.Country + " " + x.Overseas.Ip + (Probe.IsLeak(x) ? "  ✗ 看起来是国内 IP，请检查！" : "")
                            : "\n海外出口暂时没测出来，托盘图标稍后会更新。");
                    }
                    catch { }
                }
                string report = sb.ToString();
                OnUi(() => Done(true, report));
            });
        }

        sealed class Outcome
        {
            public bool Loaded, Egress;
            public string Detail = "";
        }

        static Outcome WaitLive(DateTime since, List<string> needles, string jumpGroup, List<string> expectMembers)
        {
            var o = new Outcome();
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < WaitSeconds)
            {
                Thread.Sleep(3000);
                if (!o.Loaded)
                {
                    o.Loaded = Verge.RuntimeHas(since, needles);
                    if (o.Loaded && jumpGroup != null && expectMembers != null)
                    {
                        // Best effort: when the API answers, the running core must list exactly these jumps.
                        List<string> live = Verge.GroupMembers(jumpGroup);
                        if (live != null && !live.SequenceEqual(expectMembers)) o.Loaded = false;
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
            DialogResult r = MessageBox.Show(this,
                what + "\n断网保护一直开着，不会漏出真实 IP，只是现在海外网站可能打不开。\n\n要恢复成修改前的配置吗？（推荐）",
                "ClashGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1);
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
                    string err = Verge.Restart();
                    if (err != null) msg = "已经把配置恢复成修改前的样子，但是：" + err;
                    else
                    {
                        Outcome back = WaitLive(t0, new List<string>(), null, null);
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
            if (_app != null) _app.RefreshNow();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_busy && e.CloseReason == CloseReason.UserClosing)
            {
                MessageBox.Show(this, "正在保存和检查，等它结束再关。", "ClashGuard");
                e.Cancel = true;
                return;
            }
            if (_ed != null && _ed.Dirty && !_preview && e.CloseReason == CloseReason.UserClosing)
            {
                DialogResult r = MessageBox.Show(this, "有改动还没保存：\n• " + string.Join("\n• ", _ed.Changes) + "\n\n不保存直接关闭吗？",
                    "ClashGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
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
            public RepaintingFlowPanel() { DoubleBuffered = true; ResizeRedraw = true; }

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
                else if (k == "to-direct") { _ed.SwitchToDirect(); SetHint(_hintJump, true, "会改成直连，点下面的「保存并生效」才会写进配置"); Render(); }
                else if (k == "exit") { _tbExit.Text = v; ReplaceExit(); }
                else if (k == "add-route") { _tbRoute.Text = v; AddRoute(); }
                else if (k == "type-jump") _tbJump.Text = v;
            }
        }
    }
}
