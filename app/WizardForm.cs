using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace ClashGuard
{
    /// <summary>
    /// First-time deploy, the same scripts as a deploy by hand (docs/INSTALL.md), clicked through:
    /// welcome + checks → connection mode → nodes → write profile → service + TUN → kill
    /// switch → done. Every system change goes through the repo's scripts via the runner
    /// window. Until protection is on, ClashGuard opens it on every start; when an earlier
    /// run already wrote the profile, it picks up at 服务和 TUN instead of asking for the
    /// nodes again.
    /// </summary>
    sealed class WizardForm : Form
    {
        /// <summary>A: jump → residential; B: residential only; C: jump only, no residential yet.</summary>
        enum Mode { Chain, Direct, Jump }

        static readonly string[] Steps = { L.T("欢迎", "Welcome"), L.T("连接方式", "Connection"), L.T("节点信息", "Nodes"), L.T("写入配置", "Profile"), L.T("服务和 TUN", "Service and TUN"), L.T("开启保护", "Protection"), L.T("完成", "Done") };
        static readonly string[] Subtitles =
        {
            L.T("先检查这台电脑是否满足部署条件，全部通过后点击「开始」。", "First check that this PC is ready; when everything passes, click Start."),
            L.T("选择海外流量的出口方式。不确定时选 A；暂无住宅代理时选 B。", "Choose how overseas traffic exits: A if unsure, B without a residential yet."),
            L.T("粘贴节点信息，每一项下方会显示识别出的内容。", "Paste the node details; what was recognized shows under each."),
            L.T("确认配置无误后，写入 Clash Verge。", "Check the profile, then write it to Clash Verge."),
            L.T("在 Clash Verge 中完成两步设置，下面六项全部通过后即可继续。", "Make two settings in Clash Verge; continue once all six checks below pass."),
            L.T("最后一步：开启断网保护。", "Last step: turn protection on."),
            "",
        };

        readonly TrayApp _app;
        readonly Stepper _stepper;
        readonly Label _title, _subtitle;
        readonly Panel _host;
        readonly FlatButton _back, _next, _cancel;
        readonly Timer _poll;
        readonly List<Control> _pages = new List<Control>();
        readonly int _cw; // content width
        int _page;
        bool _busy;

        // state
        Mode _mode = Mode.Chain;
        JumpNode _j1, _j2;
        Residential _res;
        bool _installed, _deployed;
        string _pendingProfile;
        // An earlier run wrote the profile and stopped before 开启保护: what it wrote, one line.
        string _resume;
        List<string> _fakeOthers; // preview only

        bool UsesJumps { get { return _mode != Mode.Direct; } }
        bool UsesResidential { get { return _mode != Mode.Jump; } }

        // page 0
        StatusLine _p0Location, _p0Verge, _p0Init, _p0Others, _p0Protect;
        FlatButton _p0Winget, _p0Download, _p0InitBtn, _p0StopOthers, _p0OffBtn, _p0Folder;
        Callout _p0Resume;
        Control _p0ResumeRow;
        bool _p0Ok;
        // page 1
        ChoiceCard _rbChain, _rbDirect, _rbJump;
        // page 2
        TextBox _tbJ1, _tbJ2, _tbRes;
        StatusLine _lbJ1, _lbJ2, _lbRes;
        Control _jumpBox, _resBox;
        // page 6
        Callout _p6Jump;
        // page 3
        Label _p3Summary;
        StatusLine _p3Status;
        FlatButton _p3Install;
        // page 4
        StatusLine[] _p4Checks;
        string[] _p4Names;
        StatusLine _p4Hint;
        FlatButton _p4StopOthers;
        // 一直过不去: the diagnostics export on the install, TUN and deploy pages
        Control _p3Help, _p4Help, _p5Help;
        DateTime? _p4FailSince;
        DateTime? _rulesMissingSince;  // 服务和 TUN: since when the core runs but the rule sets are missing
        DateTime _rulesRetryAt;        // when the core was last asked to download them again
        string _rulesError = "";       // what it said then
        bool _p4Ok;
        int _p4Busy;
        // page 5
        StatusLine _p5Status;
        FlatButton _p5Deploy;

        // Preview mode (ClashGuard.exe --preview-wizard <page>): no tray, no actions,
        // free navigation. For checking the layout; nothing on the machine changes.
        readonly bool _preview;
        LocalState _previewLocal;

        bool Restricted { get { return _app != null ? _app.Restricted : Paths.DataDirIsFallback; } }

        LocalState Local
        {
            get { return _app != null ? _app.Local : (_previewLocal ?? (_previewLocal = Probe.Local())); }
        }

        bool Run(ScriptAction a, Action<int?> done)
        {
            if (_app == null)
            {
                Dialog.Show(this, L.T("预览模式不执行任何操作（", "Preview mode does nothing (") + a.Title + L.T("）。", ")."), "ClashGuard");
                return false;
            }
            return _app.RunAction(a, this, done);
        }

        /// <param name="variant">chain (default), direct, jump, resume (page 0 after an earlier run wrote the profile),
        /// others (v2rayN / sing-box still running: page 0's check, page 4's hint), stuck, rules (page 4: the rule sets failing)
        /// or unloaded (page 4: Clash Verge runs without the profile written for it)</param>
        public static WizardForm Preview(int page, string variant = null)
        {
            var w = new WizardForm(null);
            w._tbJ1.Text = "hysteria2://example-password@hy.example.com:443/?sni=hy.example.com#HY2-Tokyo";
            w._tbJ2.Text = "vless://not-a-uuid@203.0.113.10:443?security=reality";
            w._tbRes.Text = "192.0.2.5:1080:user1:example";
            if (variant == "direct") w.PickMode(Mode.Direct);
            else if (variant == "jump") w.PickMode(Mode.Jump);
            else if (variant == "resume")
            {
                w.PickMode(Mode.Chain);
                w.SetResume(L.T("链式代理：跳板「HY2-Tokyo」→ 住宅「ResidentialSOCKS5」", "Chained: jump \"HY2-Tokyo\" → residential \"ResidentialSOCKS5\""));
            }
            else if (variant == "others")
            {
                w.PickMode(Mode.Direct);
                w._fakeOthers = new List<string> { "sing-box", "v2rayN", "xray" };
            }
            else if (variant == "stuck") w._fakeOthers = new List<string>(); // page 4 failing for minutes, page 5 failed
            else if (variant == "rules") w._fakeOthers = new List<string>(); // page 4: only the rule sets missing, retry failed
            else if (variant == "unloaded") w._fakeOthers = new List<string>(); // page 4: profiles.yaml unreadable, Clash Verge has no profile
            w.Go(Math.Max(0, Math.Min(page, Steps.Length - 1)));
            if (variant == "stuck" && w._page == 4)
            {
                w._p4FailSince = DateTime.Now.AddMinutes(-2);
                w.RenderTun(new CoreCheck.Readiness { Gui = true, Service = true, Tun = false, Port = true, Loaded = true }, w._fakeOthers);
            }
            else if (variant == "stuck" && w._page == 5) w.DeployDone(3);
            if (variant == "stuck" && (w._page == 4 || w._page == 5))
            {
                Control help = w._page == 4 ? w._p4Help : w._p5Help;
                w.Shown += (s, e) => ((ScrollableControl)w._pages[w._page]).ScrollControlIntoView(help);
            }
            else if (variant == "rules" && w._page == 4)
            {
                w._p4FailSince = DateTime.Now.AddMinutes(-2);
                w.RenderTun(new CoreCheck.Readiness { Gui = true, Service = true, Tun = true, Port = true, Loaded = true, Egress = true, RulesDetail = "loyalsoldier-direct: net/http: TLS handshake timeout" }, w._fakeOthers);
                w.Shown += (s, e) => ((ScrollableControl)w._pages[w._page]).ScrollControlIntoView(w._p4Help);
            }
            else if (variant == "unloaded" && w._page == 4)
                w.RenderTun(new CoreCheck.Readiness { Gui = true, Service = true, Tun = true, Port = true, EgressDetail = L.T("超时", "timed out") }, w._fakeOthers);
            else if (w._fakeOthers != null && w._page == 4)
                w.RenderTun(new CoreCheck.Readiness { Gui = true, Service = true, Tun = true, Port = true, Loaded = true, EgressDetail = L.T("超时", "timed out") }, w._fakeOthers);
            if ((variant == "unloaded" || variant == "others") && w._page == 4)
                w.Shown += (s, e) => ((ScrollableControl)w._pages[w._page]).ScrollControlIntoView(w._p4StopOthers.Visible ? (Control)w._p4StopOthers : w._p4Checks[w._p4Checks.Length - 1]);
            w.Shown += (s, e) => w.ActiveControl = null; // no focused box with its text selected in screenshots
            return w;
        }

        public WizardForm(TrayApp app)
        {
            _app = app;
            _preview = app == null;
            Text = L.T("ClashGuard · 部署向导", "ClashGuard · Setup wizard") + (_preview ? L.T("（预览，不会执行任何操作）", " (preview, nothing runs)") : "");
            Theme.Window(this);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = Ui.Size(860, 640);
            MinimumSize = Ui.Size(780, 560);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            if (Height > wa.Height - Ui.Px(20)) Height = Math.Max(MinimumSize.Height, wa.Height - Ui.Px(20));
            _cw = Ui.Px(580);

            // left: the steps
            var side = new Panel { Dock = DockStyle.Left, Width = Ui.Px(200), BackColor = Theme.Rail };
            side.Controls.Add(new Label { Text = L.T("部署向导", "Setup wizard"), AutoSize = true, Font = Theme.H2, Location = new Point(Ui.Px(20), Ui.Px(22)) });
            side.Controls.Add(new Label
            {
                Text = L.T("约需 5-10 分钟，期间会弹出\n几次管理员确认（UAC）", "About 5-10 minutes; Windows\nasks for approval (UAC)\na few times"), AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small,
                Location = new Point(Ui.Px(20), Ui.Px(50)),
            });
            _stepper = new Stepper(Steps) { Location = new Point(0, Ui.Px(100)), Size = new Size(Ui.Px(200), Ui.Px(46) * Steps.Length + Ui.Px(10)) };
            side.Controls.Add(_stepper);
            var line = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Theme.Border };

            // right: title, the page, buttons
            var header = new Panel { Dock = DockStyle.Top, Height = Ui.Px(84) };
            _title = new Label { AutoSize = true, Font = Theme.Title, Location = new Point(Ui.Px(28), Ui.Px(18)) };
            _subtitle = new Label { AutoSize = true, ForeColor = Theme.Muted, Location = new Point(Ui.Px(30), Ui.Px(54)), MaximumSize = new Size(_cw, 0) };
            header.Controls.Add(_title);
            header.Controls.Add(_subtitle);

            _host = new Panel { Dock = DockStyle.Fill, Padding = Ui.Pad(28, 4, 8, 4) };

            var bar = new Panel { Dock = DockStyle.Bottom, Height = Ui.Px(64), BackColor = Theme.Rail };
            var barLine = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border };
            bar.Controls.Add(barLine);
            _cancel = new FlatButton(L.T("关闭", "Close"), ButtonKind.Ghost);
            _next = new FlatButton(L.T("下一步", "Next"), ButtonKind.Primary) { MinimumSize = new Size(Ui.Px(110), 0) };
            _back = new FlatButton(L.T("上一步", "Back"));
            _cancel.Click += (s, e) => Close();
            _next.Click += (s, e) => Next();
            _back.Click += (s, e) => Back();
            bar.Controls.Add(_cancel);
            bar.Controls.Add(_back);
            bar.Controls.Add(_next);
            bar.Resize += (s, e) => LayoutBar(bar);

            Controls.Add(_host);
            Controls.Add(header);
            Controls.Add(bar);
            Controls.Add(line);
            Controls.Add(side);

            _pages.Add(BuildPrepare());
            _pages.Add(BuildMode());
            _pages.Add(BuildNodes());
            _pages.Add(BuildInstall());
            _pages.Add(BuildTun());
            _pages.Add(BuildDeploy());
            _pages.Add(BuildDone());
            foreach (Control p in _pages) { p.Visible = false; _host.Controls.Add(p); }

            _poll = new Timer { Interval = 3000 };
            _poll.Tick += (s, e) => Poll();
            if (!_preview) DetectResume();
            Go(0);
            LayoutBar(bar);
        }

        // ------------------------------------------------------------ resume

        /// <summary>
        /// Not deployed yet, and Clash Verge's current profile is one this wizard generated
        /// (an earlier run stopped after 写入配置): offer to go on from 服务和 TUN.
        /// </summary>
        void DetectResume()
        {
            try
            {
                if (File.Exists(Paths.OffScript)) return;
                string err;
                string path = ProfileEditor.CurrentProfilePath(out err);
                if (path == null || !File.Exists(path)) return;
                string first;
                using (var r = new StreamReader(path, Encoding.UTF8)) first = r.ReadLine() ?? "";
                if (!first.StartsWith("# Generated by ClashGuard", StringComparison.Ordinal)) return;
                ProfileEditor ed = ProfileEditor.Load(path);
                if (ed.Problem != null) return;
                var jumps = ed.Jumps.Where(j => !j.Dead).Select(j => L.T("「", "\"") + j.Name + L.T("」", "\"")).ToList();
                string res = ed.Exits.Count == 0 ? "" : L.T("住宅「", "residential \"") + string.Join(L.T("」「", "\", \""), ed.Exits.Select(x => x.Name)) + L.T("」", "\"");
                if (ed.NoResidential)
                {
                    PickMode(Mode.Jump);
                    SetResume(L.T("直连：跳板", "Direct: jump ") + string.Join("", jumps));
                }
                else if (ed.Chain)
                {
                    PickMode(Mode.Chain);
                    SetResume(L.T("链式代理：跳板", "Chained: jump ") + string.Join("", jumps) + " → " + res);
                }
                else
                {
                    PickMode(Mode.Direct);
                    SetResume(L.T("只用住宅：", "Residential only: ") + res);
                }
                App.Log("wizard: resume after an earlier run (" + (ed.NoResidential ? "jump" : ed.Chain ? "chain" : "direct") + ")");
            }
            catch (Exception e) { App.Log("wizard resume: " + e.Message); }
        }

        void SetResume(string what)
        {
            _resume = what;
            _installed = what != null;
            if (what != null)
                _p0Resume.Set(Mark.Info, L.T("上次已将配置写入 Clash Verge（", "Last time the profile was written to Clash Verge (") + what + L.T("）。\n", ").\n") +
                                         L.T("下面的检查通过后点击「继续」，将从「服务和 TUN」继续，无需重新填写节点。", "Once the checks below pass, click Continue to go on from Service and TUN without entering the nodes again."));
            _p0Resume.Visible = _p0ResumeRow.Visible = what != null;
        }

        void LayoutBar(Panel bar)
        {
            int y = (bar.Height - _next.Height) / 2, pad = Ui.Px(24);
            _cancel.Location = new Point(Ui.Px(20), y);
            _next.Location = new Point(bar.Width - pad - _next.Width, y);
            _back.Location = new Point(_next.Left - Ui.Px(10) - _back.Width, y);
        }

        // ------------------------------------------------------------ helpers

        FlowLayoutPanel Page()
        {
            var page = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
                Padding = Ui.Pad(0, 6, 0, 12),
            };
            Theme.DarkScroll(page);
            return page;
        }

        Label Para(string text, bool gray = false, bool bold = false, int width = 0)
        {
            return Ui.Text(text, width > 0 ? width : _cw, gray ? Theme.Muted : Theme.Text, Ui.Pad(0, 0, 0, 8), bold ? Theme.Strong : Theme.Body);
        }

        static void SetCheck(StatusLine l, bool? ok, string text)
        {
            l.Set(Marks.Of(ok), text);
        }

        StatusLine CheckLine(int width = 0)
        {
            var l = new StatusLine(width > 0 ? width : _cw - Ui.Px(32), Theme.Strong) { AutoHide = false, Margin = Ui.Pad(0, 4, 0, 4), QuietTail = true, TailFont = Theme.Body };
            return l;
        }

        /// <summary>
        /// 一直过不去: export the diagnostics zip (to the desktop) right here, for whoever helps with
        /// the setup. Hidden until the page's step fails, or keeps failing.
        /// </summary>
        Control HelpBox(int width)
        {
            var box = new FlowLayoutPanel
            {
                AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Visible = false,
                Margin = Ui.Pad(0, 14, 0, 0),
            };
            var line = new StatusLine(width) { AutoHide = false, QuietTail = true, TailFont = Theme.Small, Margin = Ui.Pad(0, 0, 0, 6) };
            line.Set(Mark.Info, L.T("始终无法通过？请导出诊断包，发给协助部署的人\n对方可以从中看到停在了哪一步。诊断包不含节点密码和地址，公网 IP 只保留前两段。", "Still not passing? Export diagnostics and send them to whoever helps you set up;\nthey show where it stopped. They hold no node passwords or addresses, and public IPs keep only their first two parts."));
            box.Controls.Add(line);
            var export = Btn(L.T("导出诊断包", "Export diagnostics"), null, ButtonKind.Secondary, Theme.GlyphPackage);
            var reveal = Btn(L.T("在文件夹中显示", "Show in folder"), null, ButtonKind.Ghost, Theme.GlyphFolder);
            reveal.Visible = false;
            var result = new StatusLine(width - Ui.Px(24)) { Margin = Ui.Pad(24, 6, 0, 0) };
            result.Set(null, "");
            string zip = null;
            export.Click += (s, e) =>
            {
                if (_app == null) { result.Set(Mark.Ok, L.T("已保存到桌面：ClashGuard-diagnostics-preview.zip", "Saved to the Desktop: ClashGuard-diagnostics-preview.zip")); return; }
                Cursor = Cursors.WaitCursor;
                try
                {
                    zip = _app.ExportDiagnosticsZip();
                    result.Set(Mark.Ok, L.T("已保存到桌面：", "Saved to the Desktop: ") + Path.GetFileName(zip));
                    export.Text = L.T("再导出一份", "Export again");
                    reveal.Visible = true;
                }
                catch (Exception ex)
                {
                    App.Log("diagnostics failed: " + ex);
                    result.Set(Mark.Fail, L.T("导出失败：", "Export failed: ") + ex.Message);
                }
                finally { Cursor = Cursors.Default; }
            };
            reveal.Click += (s, e) => { if (zip != null) Shell.RevealInExplorer(zip); };
            FlowLayoutPanel row = Row(export, reveal);
            row.Margin = Ui.Pad(24, 0, 0, 0);
            box.Controls.Add(row);
            box.Controls.Add(result);
            return box;
        }

        static FlowLayoutPanel Row(params Control[] cs)
        {
            var r = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Margin = Ui.Pad(24, 2, 0, 8) };
            foreach (Control c in cs) r.Controls.Add(c);
            return r;
        }

        static FlatButton Btn(string text, EventHandler click, ButtonKind kind = ButtonKind.Secondary, char glyph = '\0')
        {
            var b = new FlatButton(text, kind, glyph);
            b.Click += click;
            return b;
        }

        Section Card(string title = null, string subtitle = null)
        {
            return new Section(_cw, title, subtitle);
        }

        // ------------------------------------------------------------ navigation

        void Go(int page)
        {
            if (page < 0 || page >= _pages.Count) return;
            _pages[_page].Visible = false;
            _page = page;
            _pages[_page].Visible = true;
            _title.Text = _page == 6 ? L.T("部署完成", "Setup is done") : _page == 0 ? (_resume != null ? L.T("欢迎回来", "Welcome back") : L.T("欢迎使用 ClashGuard", "Welcome to ClashGuard")) : Steps[_page];
            string sub = _page == 0 && _resume != null ? Subtitles[0].Replace(L.T("「开始」", "Start"), L.T("「继续」", "Continue")) : Subtitles[_page];
            _subtitle.Text = sub.Length > 0 ? L.T("第 ", "Step ") + (_page + 1) + L.T(" 步，共 ", " of ") + Steps.Length + L.T(" 步 · ", " · ") + sub : "";
            _stepper.Current = _page == 6 && _deployed ? Steps.Length : _page;
            if (_page == 2) { _jumpBox.Visible = UsesJumps; _resBox.Visible = UsesResidential; }
            if (_page == 3) RenderSummary();
            if (_page == 6) _p6Jump.Visible = _mode == Mode.Jump;
            if (_page == 4) EnsureVergeOpen();
            if (_page == 0 || _page == 4) { _poll.Start(); Poll(); }
            else _poll.Stop();
            UpdateButtons();
        }

        void UpdateButtons()
        {
            _back.Visible = _page > 0 && _page < 6;
            _back.Enabled = !_busy && _page > 0 && _page < 6 && !_deployed;
            _next.Text = _page == 6 ? L.T("完成", "Done") : _page == 0 ? (_resume != null ? L.T("继续", "Continue") : L.T("开始", "Start")) : L.T("下一步", "Next");
            bool can;
            switch (_page)
            {
                case 0: can = _p0Ok; break;
                case 2:
                    can = (!UsesResidential || _res != null) &&
                          (!UsesJumps || (_j1 != null && (_tbJ2.Text.Trim().Length == 0 || _j2 != null)));
                    break;
                case 3: can = _installed; break;
                case 4: can = _p4Ok; break;
                case 5: can = _deployed; break;
                default: can = true; break;
            }
            _next.Enabled = !_busy && (can || _preview);
            if (_next.Parent != null) LayoutBar((Panel)_next.Parent);
        }

        void Back()
        {
            // Picked up after 写入配置: the nodes the earlier run wrote are not in the boxes, so going
            // back from 服务和 TUN means pasting them again (closing the wizard keeps the resume).
            if (_resume != null && _page == 4)
            {
                DialogResult r = Dialog.Show(this,
                    L.T("上次写入的节点不会自动填回。返回「节点信息」后，需要重新粘贴节点，再写入一次配置。", "The nodes written last time are not filled back in. Back on Nodes, paste them again and write the profile once more."),
                    "ClashGuard", MessageBoxButtons.OKCancel, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1,
                    L.T("返回节点信息", "Back to Nodes"), L.T("取消", "Cancel"));
                if (r != DialogResult.OK) return;
                SetResume(null);
                Go(2);
                return;
            }
            Go(_page - 1);
        }

        void Next()
        {
            if (_page == 6) { Close(); return; }
            Go(_page == 0 && _resume != null ? 4 : _page + 1);
        }

        void Poll()
        {
            if (_page == 0) RefreshPrepare();
            else if (_page == 4) RefreshTun();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Not deployed yet: ClashGuard brings the wizard back on its next start, so say so.
            if (!_deployed && !_preview && e.CloseReason == CloseReason.UserClosing)
            {
                bool typed = !_installed && (_tbJ1.Text.Trim().Length > 0 || _tbJ2.Text.Trim().Length > 0 || _tbRes.Text.Trim().Length > 0);
                string what = _installed
                    ? L.T("配置已写入 Clash Verge，但断网保护尚未开启，真实 IP 仍未受到保护。\n下次打开 ClashGuard 时会回到这里，从「服务和 TUN」继续，无需重新填写节点。", "The profile is in Clash Verge, but protection is not on yet, so the real IP is not protected.\nNext time ClashGuard opens, it comes back here and goes on from Service and TUN without entering the nodes again.")
                    : L.T("部署尚未完成，ClashGuard 目前还不能保护这台电脑。\n下次打开 ClashGuard 时会回到这里继续", "Setup is not finished, so ClashGuard cannot protect this PC yet.\nNext time ClashGuard opens, it comes back here") +
                      (typed ? L.T("（已填写的节点信息尚未写入配置，届时需要重新粘贴）", " (the node details entered are not in the profile yet and must be pasted again then)") : "") + L.T("。", ".");
                DialogResult r = Dialog.Show(this, what,
                    L.T("ClashGuard · 关闭部署向导？", "ClashGuard · Close the setup wizard?"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2,
                    L.T("关闭向导", "Close the wizard"), L.T("继续部署", "Keep setting up"));
                if (r != DialogResult.Yes) { e.Cancel = true; return; }
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _poll.Stop();
            _poll.Dispose();
            DeletePending();
            base.OnFormClosed(e);
        }

        // ------------------------------------------------------------ 0. prepare

        Control BuildPrepare()
        {
            FlowLayoutPanel p = Page();
            // An earlier run already wrote the profile (SetResume fills it in).
            _p0Resume = new Callout(_cw) { Visible = false };
            p.Controls.Add(_p0Resume);
            var again = Btn(L.T("重新填写节点", "Enter the nodes again"), (s, e) => { SetResume(null); Go(0); }, ButtonKind.Ghost, Theme.GlyphUndo);
            _p0ResumeRow = Row(again);
            _p0ResumeRow.Margin = Ui.Pad(0, 0, 0, 8);
            _p0ResumeRow.Visible = false;
            p.Controls.Add(_p0ResumeRow);

            Section intro = Card(L.T("部署完成后，这台电脑将这样联网", "Once set up, this PC goes online like this"));
            foreach (string line in new[]
            {
                L.T("国内网站不经过代理，速度与平时相同", "Domestic sites skip the proxy and are as fast as ever"),
                L.T("海外网站全部经过你的代理（经住宅，或直连跳板）", "All overseas sites go through your proxy (the residential, or the jump directly)"),
                L.T("代理一旦断开即自动断网，真实 IP 不会泄漏", "The network is cut as soon as the proxy drops, so the real IP does not leak"),
            })
            {
                var l = new StatusLine(intro.ContentWidth, Theme.Body) { AutoHide = false, Margin = Ui.Pad(0, 3, 0, 3) };
                l.Set(Mark.Ok, line);
                intro.Add(l);
            }
            p.Controls.Add(intro);

            Section checks = Card(L.T("检查环境", "Check this PC"));
            _p0Location = CheckLine();
            _p0Folder = Btn(L.T("打开 ClashGuard 所在文件夹", "Open ClashGuard's folder"), (s, e) => Shell.Open(Paths.ExeDir), ButtonKind.Secondary, Theme.GlyphFolder);
            _p0Verge = CheckLine();
            _p0Winget = Btn(L.T("用 winget 自动安装", "Install with winget"), (s, e) => RunAndRefresh(ScriptAction.InstallClashVerge()), ButtonKind.Primary);
            _p0Download = Btn(L.T("打开下载页（选 x64-setup.exe）", "Open the download page (pick x64-setup.exe)"), (s, e) => Shell.Open("https://github.com/clash-verge-rev/clash-verge-rev/releases"), ButtonKind.Secondary, Theme.GlyphOpen);
            _p0Init = CheckLine();
            _p0InitBtn = Btn(L.T("打开一次 Clash Verge", "Open Clash Verge once"), (s, e) => OpenClashVerge(), ButtonKind.Secondary, Theme.GlyphOpen);
            _p0Others = CheckLine();
            _p0StopOthers = Btn(L.T("关闭这些程序", "Close these programs"), (s, e) => StopOthers(), ButtonKind.Primary, Theme.GlyphPower);
            _p0Protect = CheckLine();
            _p0OffBtn = Btn(L.T("关闭保护", "Turn protection off"), (s, e) => { if (_app == null || _app.ConfirmOff(this)) RunAndRefresh(ScriptAction.Off()); }, ButtonKind.Danger, Theme.GlyphPower);
            checks.Add(_p0Location, Row(_p0Folder), _p0Verge, Row(_p0Winget, _p0Download), _p0Init, Row(_p0InitBtn),
                       _p0Others, Row(_p0StopOthers), _p0Protect, Row(_p0OffBtn));
            p.Controls.Add(checks);

            Section need = Card(L.T("需要准备", "You need"));
            need.Add(Para(
                L.T("• 跳板节点的分享链接（hysteria2://、vless:// 等），1-2 个\n", "• Share links for 1-2 jump nodes (hysteria2://, vless:// and the like)\n") +
                L.T("• 住宅 SOCKS5：host、端口、账号、密码\n", "• A residential SOCKS5: host, port, username, password\n") +
                L.T("暂无住宅代理也可以先部署（下一步选择「直连」，只经跳板），之后在「管理节点」中添加住宅；如果住宅服务商支持从你的网络直接连接，也可以不使用跳板（选择「只用住宅」）。", "Without a residential proxy you can still set up now (choose Direct in the next step, through the jump only) and add the residential later in Nodes. If the residential provider accepts direct connections from your network, you can also skip the jump (choose Residential only)."),
                false, false, need.ContentWidth));
            p.Controls.Add(need);
            return p;
        }

        void RefreshPrepare()
        {
            bool restricted = Restricted;
            SetCheck(_p0Location, !restricted, restricted
                ? L.T("程序受到安全软件限制。", "The program is restricted by security software.") + TrayApp.RestrictedText.Replace("\n", "")
                : L.T("程序位置正常", "The program's location is fine"));
            _p0Folder.Parent.Visible = restricted;

            string verge = Paths.FindClashVergeExe();
            SetCheck(_p0Verge, verge != null, verge != null ? L.T("已安装 Clash Verge Rev", "Clash Verge Rev is installed") : L.T("尚未安装 Clash Verge Rev：可通过 winget 安装，或下载安装包安装后回到这里", "Clash Verge Rev is not installed: install it with winget, or download the installer, install it and come back"));
            bool winget = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe"));
            _p0Winget.Visible = winget;
            _p0Winget.Parent.Visible = verge == null;

            bool init = Directory.Exists(Paths.VergeDataDir);
            SetCheck(_p0Init, verge == null ? (bool?)null : init,
                init ? L.T("Clash Verge 已初始化", "Clash Verge is initialized") : L.T("需要先打开一次 Clash Verge（以生成配置目录），打开后无需做任何设置", "Open Clash Verge once first (to create its profile folder); no settings are needed"));
            _p0InitBtn.Parent.Visible = verge != null && !init;

            // Another proxy client (v2rayN with sing-box's TUN, ...) takes the traffic: 服务和 TUN would
            // never pass. deploy.ps1 stops them too, but only at 开启保护, after that step.
            List<string> others = _fakeOthers ?? CoreCheck.OtherProxyClients();
            string proxy = others.Count == 0 ? CoreCheck.ForeignSystemProxy() : null;
            bool othersOk = others.Count == 0 && proxy == null;
            SetCheck(_p0Others, othersOk,
                others.Count > 0 ? string.Join(L.T("、", ", "), others) + L.T(" 仍在运行，会与 Clash Verge 争用网络（导致后面的「服务和 TUN」一步无法通过）。请点击「关闭这些程序」，或右键它的托盘图标选择「退出」", " is still running and competes with Clash Verge for the network (so the Service and TUN step would fail). Click Close these programs, or right-click its tray icon and choose Quit") :
                proxy != null ? L.T("系统代理仍指向 ", "The system proxy still points at ") + proxy + L.T("（其他代理软件遗留的设置），浏览器将无法打开网页。请点击「清除系统代理」", " (left by other proxy software), so browsers cannot open pages. Click Clear system proxy") :
                L.T("没有其他代理软件（v2rayN 等）在运行", "No other proxy software (v2rayN and the like) is running"));
            _p0StopOthers.Text = others.Count > 0 ? L.T("关闭这些程序", "Close these programs") : L.T("清除系统代理", "Clear system proxy");
            _p0StopOthers.Parent.Visible = !othersOk;

            LocalState l = Local;
            bool deployed = l != null && l.Deployed;
            bool on = deployed && !l.OffFlag && l.KillSwitchOn;
            SetCheck(_p0Protect, l == null ? (bool?)null : !on,
                l == null ? L.T("正在检查断网保护状态…", "Checking protection…") :
                on ? L.T("断网保护正在运行。如需重新部署，请先关闭保护（向导最后会重新开启）。如果只是添加跳板、更换住宅或连接方式，请使用「管理节点」，无需关闭保护", "Protection is on. To set up again, turn it off first (the wizard turns it back on at the end). To add a jump or change the residential or connection mode, use Nodes; protection can stay on") :
                deployed ? L.T("此前已部署，保护目前处于关闭状态，可以重新配置", "Set up before, and protection is off now; ready to set up again") : L.T("尚未部署，可以开始", "Not set up yet; ready to start"));
            _p0OffBtn.Parent.Visible = on;

            _p0Ok = !restricted && verge != null && init && l != null && !on && othersOk;
            UpdateButtons();
        }

        /// <summary>「关闭这些程序」 on the welcome page and on 服务和 TUN.</summary>
        void StopOthers()
        {
            if (_preview) { Dialog.Show(this, L.T("预览模式不执行任何操作（关闭其他代理软件）。", "Preview mode does nothing (closing other proxy software)."), "ClashGuard"); return; }
            List<string> left = CoreCheck.StopOtherProxyClients();
            // With TUN on, v2rayN / sing-box run as administrator: end them with one UAC prompt.
            if (left.Count > 0 && CoreCheck.KillElevated(left)) left = CoreCheck.StopOtherProxyClients();
            if (left.Count > 0)
                Dialog.Show(this,
                    string.Join(L.T("、", ", "), left) + L.T(" 仍在运行（它以管理员权限启动，无法自动关闭）。\n\n", " is still running (it was started as administrator, so it cannot be closed automatically).\n\n") +
                    L.T("请右键它的托盘图标（v2rayN 是右下角的 V 字图标），选择「退出」。关闭后本页会自动更新为通过。", "Right-click its tray icon (v2rayN is the V icon at the bottom right) and choose Quit. This page turns to passed once it is closed."),
                    "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Poll();
        }

        void OpenClashVerge()
        {
            string exe = Paths.FindClashVergeExe();
            if (exe != null) Shell.Open(exe);
        }

        /// <summary>
        /// 服务和 TUN needs Clash Verge open: 写入配置 quits it, and the core it leaves running keeps the
        /// old profile (so the overseas test and the rule sets fail) until Clash Verge starts again.
        /// </summary>
        void EnsureVergeOpen()
        {
            if (_preview) return;
            Process[] gui = Process.GetProcessesByName("clash-verge");
            bool running = gui.Length > 0;
            foreach (Process x in gui) x.Dispose();
            if (running) return;
            App.Log("wizard: Clash Verge not running, opening it");
            OpenClashVerge();
        }

        void RunAndRefresh(ScriptAction a)
        {
            _busy = true;
            UpdateButtons();
            bool started = Run(a, code =>
            {
                _busy = false;
                if (_app != null) _app.RefreshNow();
                Poll();
                UpdateButtons();
            });
            if (!started) { _busy = false; UpdateButtons(); }
        }

        // ------------------------------------------------------------ 1. mode

        Control BuildMode()
        {
            FlowLayoutPanel p = Page();
            _rbChain = new ChoiceCard(L.T("A. 链式代理（推荐）", "A. Chained (recommended)"),
                L.T("本机 → 跳板节点 → 住宅 SOCKS5 → 网站\n需要跳板节点和住宅 SOCKS5。网站看到的是住宅 IP；住宅服务商只能看到跳板的 IP，本地网络只能看到你在连接跳板节点。", "PC → Jump node → Residential SOCKS5 → Site\nNeeds a jump node and a residential SOCKS5. Sites see the residential IP; the residential provider sees only the jump's IP, and your local network sees only that you connect to the jump node."), _cw)
            { Checked = true, Margin = Ui.Pad(0, 0, 0, 10) };
            _rbDirect = new ChoiceCard(L.T("C. 只用住宅（不用跳板）", "C. Residential only (no jump)"),
                L.T("本机 → 住宅 SOCKS5 → 网站\n只需住宅 SOCKS5，前提是服务商支持从你的网络直接连接住宅。SOCKS5 本身不加密：账号密码和你访问的域名会以明文经过本地网络，住宅服务商能看到你的真实 IP，跨境 SOCKS5 也更容易受到干扰、出现断流。", "PC → Residential SOCKS5 → Site\nNeeds only the residential SOCKS5, if the provider accepts direct connections from your network. SOCKS5 itself is not encrypted: the username, password and the domains you visit cross the local network in plain text, the residential provider sees your real IP, and cross-border SOCKS5 is more prone to interference and drops."), _cw)
            { Margin = Ui.Pad(0, 0, 0, 10) };
            _rbJump = new ChoiceCard(L.T("B. 直连（不用住宅）", "B. Direct (no residential)"),
                L.T("本机 → 跳板节点 → 网站\n只需跳板节点，无需住宅。网站看到的是跳板的 IP（通常是机房 IP，而非住宅 IP），重视 IP 类型的网站可能会区别对待。断网保护同样有效；之后有了住宅，在「管理节点」中添加即可变为链式代理，无需重新部署。", "PC → Jump node → Site\nNeeds only a jump node, no residential. Sites see the jump's IP (usually a datacenter IP, not a residential one), and sites that care about the IP type may treat you differently. Protection works the same; once you have a residential, add it in Nodes to switch to Chained without setting up again."), _cw)
            { Margin = Ui.Pad(0, 0, 0, 10) };
            _rbChain.Click += (s, e) => PickMode(Mode.Chain);
            _rbDirect.Click += (s, e) => PickMode(Mode.Direct);
            _rbJump.Click += (s, e) => PickMode(Mode.Jump);
            p.Controls.Add(_rbChain);
            p.Controls.Add(_rbJump);
            p.Controls.Add(_rbDirect);
            p.Controls.Add(Para(L.T("不确定时选 A；尚未购买住宅代理时选 B。", "If unsure, pick A; if you have not bought a residential proxy yet, pick B."), true));
            return p;
        }

        void PickMode(Mode mode)
        {
            if (_mode != mode) _installed = false;
            _mode = mode;
            _rbChain.Checked = mode == Mode.Chain;
            _rbDirect.Checked = mode == Mode.Direct;
            _rbJump.Checked = mode == Mode.Jump;
            if (_page == 1) UpdateButtons();
        }

        /// <summary>The -Mode of deploy.ps1 and acceptance.ps1.</summary>
        string ModeArg { get { return _mode == Mode.Direct ? "direct" : _mode == Mode.Jump ? "jump" : "chain"; } }

        // ------------------------------------------------------------ 2. nodes

        Control BuildNodes()
        {
            FlowLayoutPanel p = Page();
            Section jump = Card(L.T("跳板节点", "Jump nodes"), L.T("支持 hysteria2://、vless://（含 REALITY）、trojan://、ss://、vmess:// 分享链接", "Share links: hysteria2://, vless:// (REALITY too), trojan://, ss://, vmess://"));
            jump.Add(Para(L.T("跳板 1（必填）", "Jump 1 (required)"), false, true, jump.ContentWidth));
            _tbJ1 = Input(jump, L.T("粘贴分享链接", "Paste a share link"));
            _lbJ1 = Hint(jump);
            jump.Add(Para(L.T("跳板 2（可选，留空则只使用一个）", "Jump 2 (optional; leave it empty to use one)"), false, true, jump.ContentWidth));
            _tbJ2 = Input(jump, L.T("可以留空", "May stay empty"));
            _lbJ2 = Hint(jump);
            _jumpBox = jump;
            p.Controls.Add(jump);

            Section res = Card(L.T("住宅 SOCKS5（必填）", "Residential SOCKS5 (required)"), L.T("host:端口:用户名:密码，或 socks5://用户名:密码@host:端口", "host:port:username:password, or socks5://username:password@host:port"));
            _tbRes = Input(res, L.T("host:端口:用户名:密码", "host:port:username:password"));
            _lbRes = Hint(res);
            _resBox = res;
            p.Controls.Add(res);

            var privacy = new StatusLine(_cw) { AutoHide = false };
            privacy.Set(Mark.Info, L.T("这些信息只写入本机 Clash Verge 的配置文件，不会上传，也不会出现在诊断包中。", "These details go only into this PC's Clash Verge profile; they are never uploaded and never appear in diagnostics."));
            privacy.TextColor = Theme.Muted;
            p.Controls.Add(privacy);

            _tbJ1.TextChanged += (s, e) => { _j1 = ParseJump(_tbJ1, _lbJ1, true); _installed = false; UpdateButtons(); };
            _tbJ2.TextChanged += (s, e) => { _j2 = ParseJump(_tbJ2, _lbJ2, false); _installed = false; UpdateButtons(); };
            _tbRes.TextChanged += (s, e) => { _res = ParseRes(); _installed = false; UpdateButtons(); };
            return p;
        }

        static TextBox Input(Section s, string placeholder)
        {
            var box = new InputBox(s.ContentWidth, placeholder) { Margin = Ui.Pad(0, 0, 0, 4) };
            s.Add(box);
            return box.Box;
        }

        static StatusLine Hint(Section s)
        {
            var l = new StatusLine(s.ContentWidth) { Margin = Ui.Pad(0, 2, 0, 10) };
            l.Set(null, "");
            s.Add(l);
            return l;
        }

        static JumpNode ParseJump(TextBox tb, StatusLine lb, bool required)
        {
            string t = tb.Text.Trim();
            if (t.Length == 0)
            {
                lb.Set(null, "");
                return null;
            }
            try
            {
                JumpNode n = LinkParser.ParseJump(t);
                SetCheck(lb, true, n.Summary + (n.Name.Length > 0 ? " · " + n.Name : ""));
                return n;
            }
            catch (FormatException e)
            {
                SetCheck(lb, false, L.T("无法识别：", "Not recognized: ") + e.Message);
                return null;
            }
        }

        Residential ParseRes()
        {
            string t = _tbRes.Text.Trim();
            if (t.Length == 0) { _lbRes.Set(null, ""); return null; }
            try
            {
                Residential r = LinkParser.ParseResidential(t);
                SetCheck(_lbRes, true, r.Summary);
                return r;
            }
            catch (FormatException e)
            {
                SetCheck(_lbRes, false, L.T("无法识别：", "Not recognized: ") + e.Message);
                return null;
            }
        }

        // ------------------------------------------------------------ 3. install

        Control BuildInstall()
        {
            FlowLayoutPanel p = Page();
            Section sum = Card(L.T("将要写入的配置", "The profile to write"));
            _p3Summary = Para("", false, false, sum.ContentWidth);
            sum.Add(_p3Summary);
            p.Controls.Add(sum);

            Section what = Card(L.T("将执行以下操作", "What happens next"));
            what.Add(Para(L.T("按模板生成配置 → 用 Clash Verge 的内核校验 → 退出 Clash Verge → 将配置设为当前配置，并开启 TUN 和开机自启。", "Build the profile from the template → check it with Clash Verge's core → quit Clash Verge → make it the current profile, with TUN and start at login on."), true, false, what.ContentWidth));
            _p3Install = Btn(L.T("检查并写入", "Check and write"), (s, e) => Install(), ButtonKind.Primary, Theme.GlyphSave);
            _p3Install.Margin = Ui.Pad(0, 4, 0, 4);
            what.Add(_p3Install);
            _p3Status = new StatusLine(what.ContentWidth) { Margin = Ui.Pad(0, 10, 0, 0) };
            _p3Help = HelpBox(what.ContentWidth);
            _p3Status.Set(null, "");
            what.Add(_p3Status);
            what.Add(_p3Help);
            p.Controls.Add(what);
            return p;
        }

        void RenderSummary()
        {
            var sb = new StringBuilder();
            sb.AppendLine(L.T("连接方式：", "Connection: ") + (_mode == Mode.Chain ? L.T("链式代理（本机 → 跳板 → 住宅 → 网站）", "Chained (PC → jump → residential → site)") :
                                          _mode == Mode.Direct ? L.T("只用住宅（本机 → 住宅 → 网站）", "Residential only (PC → residential → site)") : L.T("直连（本机 → 跳板 → 网站，不用住宅）", "Direct (PC → jump → site, no residential)")));
            if (UsesJumps)
            {
                if (_j1 != null) sb.AppendLine(L.T("跳板 1：", "Jump 1: ") + _j1.Summary);
                if (_j2 != null) sb.AppendLine(L.T("跳板 2：", "Jump 2: ") + _j2.Summary);
            }
            if (UsesResidential && _res != null) sb.AppendLine(L.T("住宅：", "Residential: ") + _res.Summary);
            if (_mode == Mode.Jump) sb.AppendLine(L.T("住宅：暂无，之后可在「管理节点」中添加", "Residential: none yet; add it later in Nodes"));
            _p3Summary.Text = sb.ToString().TrimEnd();
            if (!_installed) _p3Status.Set(null, "");
        }

        void Status3(string text, bool? ok)
        {
            _p3Status.Set(ok == null ? Mark.Wait : Marks.Of(ok), text);
            if (ok != false) _p3Help.Visible = false;
        }

        void DeletePending()
        {
            if (_pendingProfile == null) return;
            try { if (File.Exists(_pendingProfile)) File.Delete(_pendingProfile); } catch { }
            _pendingProfile = null;
        }

        void Install()
        {
            if (_preview) { Run(ScriptAction.InstallProfile("(preview)"), null); return; }
            _busy = true;
            UpdateButtons();
            _p3Install.Enabled = false;
            Status3(L.T("正在生成配置…", "Building the profile…"), null);
            var jumps = new List<JumpNode>();
            if (UsesJumps)
            {
                jumps.Add(_j1);
                if (_j2 != null) jumps.Add(_j2);
            }
            string yaml;
            try { yaml = ProfileBuilder.Build(UsesJumps, jumps, UsesResidential ? _res : null); }
            catch (Exception e) { FailInstall(L.T("生成配置失败：", "Building the profile failed: ") + e.Message); return; }

            DeletePending();
            _pendingProfile = Path.Combine(Paths.DataDir, "guard-pending.yaml");
            File.WriteAllText(_pendingProfile, yaml, new UTF8Encoding(false));
            string path = _pendingProfile;
            Status3(L.T("正在用 Clash Verge 的内核校验配置…", "Checking the profile with Clash Verge's core…"), null);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                string err = null, skipped = null;
                try { err = CoreCheck.Validate(path); }
                catch (Exception e) { skipped = e.Message; }
                BeginInvoke((Action)(() => AfterValidate(path, err, skipped)));
            });
        }

        void AfterValidate(string path, string err, string skipped)
        {
            if (err != null)
            {
                DeletePending();
                FailInstall(L.T("内核校验未通过：", "The core check failed: ") + err + L.T("\n请返回上一步检查节点信息（常见原因：链接复制不完整、REALITY 公钥有误）。", "\nGo back a step and check the node details (common causes: a link copied only in part, a wrong REALITY public key)."));
                return;
            }
            string note = skipped != null ? L.T("（未进行内核校验：", "(no core check: ") + skipped + L.T("）\n", ")\n") : L.T("内核校验通过。\n", "The core check passed.\n");

            Process[] gui = Process.GetProcessesByName("clash-verge");
            if (gui.Length > 0)
            {
                DialogResult r = Dialog.Show(this,
                    L.T("写入配置前需要先退出 Clash Verge（已安装服务时，内核和网络不受影响）。\n现在退出吗？", "Clash Verge must quit before the profile is written (with its service installed, the core and network are not affected).\nQuit it now?"),
                    "ClashGuard", MessageBoxButtons.OKCancel, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1,
                    L.T("退出 Clash Verge", "Quit Clash Verge"), L.T("取消", "Cancel"));
                if (r != DialogResult.OK)
                {
                    foreach (Process p in gui) p.Dispose();
                    DeletePending();
                    FailInstall(L.T("已取消：Clash Verge 仍在运行。", "Cancelled: Clash Verge is still running."), false);
                    return;
                }
                foreach (Process p in gui)
                {
                    try { p.Kill(); p.WaitForExit(5000); } catch { }
                    p.Dispose();
                }
            }

            Status3(note + L.T("正在写入…", "Writing…"), null);
            bool started = Run(ScriptAction.InstallProfile(path), code =>
            {
                DeletePending();
                _busy = false;
                _p3Install.Enabled = true;
                if (code == 0)
                {
                    _installed = true;
                    Status3(note + L.T("已写入 Clash Verge，并设为当前配置。", "Written to Clash Verge and made the current profile."), true);
                    UpdateButtons();
                    Go(4);
                }
                else
                {
                    FailInstall(note + L.T("写入失败（退出码 ", "Writing failed (exit code ") + (code.HasValue ? code.Value.ToString() : L.T("无", "none")) + L.T("）。执行窗口中有具体的错误信息，修正后请再次点击「检查并写入」。", "). The run window has the details; fix it and click Check and write again."));
                }
            });
            if (!started)
            {
                DeletePending();
                FailInstall(L.T("无法开始写入：另一个操作仍在运行。请等它完成后再次点击「检查并写入」。", "Cannot start writing: another task is still running. Wait for it, then click Check and write again."), false);
            }
        }

        void FailInstall(string message, bool help = true)
        {
            _busy = false;
            _p3Install.Enabled = true;
            Status3(message, false);
            _p3Help.Visible = help;
            UpdateButtons();
        }

        // ------------------------------------------------------------ 4. service + TUN

        Control BuildTun()
        {
            FlowLayoutPanel p = Page();
            Section how = Card(L.T("在 Clash Verge 中操作", "In Clash Verge"));
            how.Add(Para(L.T("1. ClashGuard 会自动打开 Clash Verge，没有看到窗口时点击下面的「打开 Clash Verge」\n2. 设置 → 虚拟网卡模式 → 安装服务（弹出 UAC 时选择「是」）\n3. 打开「虚拟网卡模式」开关", "1. ClashGuard opens Clash Verge for you; if no window shows, click Open Clash Verge below\n2. Settings → TUN mode → Install service (choose Yes when UAC asks)\n3. Turn the TUN mode switch on"), false, false, how.ContentWidth));
            var open = Btn(L.T("打开 Clash Verge", "Open Clash Verge"), (s, e) => OpenClashVerge(), ButtonKind.Primary, Theme.GlyphOpen);
            open.Margin = Ui.Pad(0, 2, 0, 8);
            how.Add(open);

            var pics = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Ui.Pad(0, 4, 0, 0) };
            int pw = (how.ContentWidth - Ui.Px(12)) / 2 - 2;
            foreach (string img in new[] { "clash-verge-install-service.png", "clash-verge-tun-switch.png" })
            {
                string f = Paths.RootDir == null ? null : Path.Combine(Paths.RootDir, "docs", "images", img);
                if (f == null || !File.Exists(f)) continue;
                var pb = new PictureBox
                {
                    Size = new Size(pw, pw * 170 / 290), SizeMode = PictureBoxSizeMode.Zoom, Cursor = Cursors.Hand,
                    BorderStyle = BorderStyle.FixedSingle, Margin = pics.Controls.Count == 0 ? Ui.Pad(0, 0, 12, 0) : Padding.Empty,
                };
                try { using (var ms = new MemoryStream(File.ReadAllBytes(f))) pb.Image = new Bitmap(Image.FromStream(ms)); } catch { continue; }
                string full = f;
                pb.Click += (s, e) => Shell.Open(full);
                pics.Controls.Add(pb);
            }
            if (pics.Controls.Count > 0) how.Add(pics);
            p.Controls.Add(how);

            Section checks = Card(L.T("检查结果", "Checks"), L.T("每 3 秒自动检查一次", "Checked every 3 seconds"));
            _p4Names = new[] { L.T("Clash Verge 服务在运行", "The Clash Verge service is running"), L.T("虚拟网卡（TUN）已连接", "The virtual adapter (TUN) is connected"), L.T("代理端口 7897 在监听", "Proxy port 7897 is listening"), L.T("Clash Verge 已加载 ClashGuard 的配置", "Clash Verge has loaded ClashGuard's profile"), L.T("外网测试通过（经 TUN 访问 Google）", "Overseas test passed (Google through TUN)"), L.T("分流规则集已下载", "The routing rule sets are downloaded") };
            _p4Checks = new StatusLine[_p4Names.Length];
            for (int i = 0; i < _p4Names.Length; i++)
            {
                _p4Checks[i] = CheckLine(checks.ContentWidth);
                SetCheck(_p4Checks[i], null, _p4Names[i]);
                checks.Add(_p4Checks[i]);
            }
            _p4Hint = new StatusLine(checks.ContentWidth) { Margin = Ui.Pad(0, 8, 0, 0) };
            _p4Hint.Set(null, "");
            checks.Add(_p4Hint);
            _p4StopOthers = Btn(L.T("关闭这些程序", "Close these programs"), (s, e) => StopOthers(), ButtonKind.Primary, Theme.GlyphPower);
            _p4StopOthers.Margin = Ui.Pad(24, 6, 0, 0);
            _p4StopOthers.Visible = false;
            checks.Add(_p4StopOthers);
            _p4Help = HelpBox(checks.ContentWidth);
            checks.Add(_p4Help);
            p.Controls.Add(checks);
            return p;
        }

        void RefreshTun()
        {
            if (_fakeOthers != null) return; // preview "others": the faked result stays
            if (Interlocked.CompareExchange(ref _p4Busy, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                CoreCheck.Readiness r = null;
                List<string> others = null;
                try
                {
                    r = CoreCheck.Ready();
                    others = CoreCheck.OtherProxyClients();
                    RetryRules(r);
                }
                catch { }
                finally { Interlocked.Exchange(ref _p4Busy, 0); }
                if (r == null || IsDisposed) return;
                try { BeginInvoke((Action)(() => RenderTun(r, others ?? new List<string>()))); } catch (InvalidOperationException) { }
            });
        }

        /// <summary>
        /// The overseas exit works but the rule sets are still missing after 15 seconds: mihomo does not
        /// retry a first download that failed (often because TUN or the exit was still coming up), so ask
        /// it to download them again, every 30 seconds, and keep its error for the check line. On the check thread.
        /// </summary>
        void RetryRules(CoreCheck.Readiness r)
        {
            if (r.Rules || !(r.Service && r.Tun && r.Port && r.Egress))
            {
                _rulesMissingSince = null;
                if (r.Rules) _rulesError = "";
                return;
            }
            DateTime now = DateTime.Now;
            if (_rulesMissingSince == null) _rulesMissingSince = now;
            if ((now - _rulesMissingSince.Value).TotalSeconds >= 15 && (now - _rulesRetryAt).TotalSeconds >= 30)
            {
                _rulesRetryAt = now;
                string err = Verge.RefetchEmptyRuleProviders();
                r.Rules = CoreCheck.RulesDownloaded();
                _rulesError = r.Rules ? "" : err ?? L.T("内核已重新下载，但文件还没出现", "the core downloaded them again, but the files have not appeared");
                App.Log("wizard: rule sets refetched, now " + (r.Rules ? "present" : "missing: " + _rulesError));
            }
            r.RulesDetail = _rulesError;
        }

        void RenderTun(CoreCheck.Readiness r, List<string> others)
        {
            bool[] ok = { r.Service, r.Tun, r.Port, r.Loaded, r.Egress, r.Rules }; // the rule sets download through the overseas exit
            // What to do, under the first check that failed only: the later ones mostly fail because of it.
            string[] fix =
            {
                L.T("在 Clash Verge 中：设置 → 虚拟网卡模式 → 安装服务，弹出 UAC 时选择「是」。", "In Clash Verge: Settings → TUN mode → Install service, and choose Yes when UAC asks."),
                L.T("在 Clash Verge 设置中打开「虚拟网卡模式」开关。刚安装完服务时，需要重新打开一次。", "Turn the TUN mode switch on in Clash Verge's settings. Right after installing the service, turn it on once more."),
                L.T("Clash Verge 未打开，或内核尚未启动：点击上方的「打开 Clash Verge」，等待其启动完成。", "Clash Verge is not open, or its core has not started: click Open Clash Verge above and wait for it to start."),
                L.T("Clash Verge 没有用上写入的配置（它首页的「订阅」显示「导入订阅」）。请点击「上一步」重新写入配置；仍然如此时，请导出诊断包。", "Clash Verge is not running the profile that was written (its home page shows Import subscription). Click Back and write the profile again; if it stays so, export diagnostics."),
                UsesJumps
                    ? L.T("通常是节点信息有误：请在 Clash Verge 的「代理」页查看 Jump 组节点的延迟。如需修改节点，点击「上一步」返回「节点信息」重新写入。", "Usually the node details are wrong: check the Jump group's node latency on Clash Verge's Proxies page. To change the nodes, click Back to return to Nodes and write them again.")
                    : L.T("请在 Clash Verge 的「代理」页查看 Overseas 组住宅的延迟。如果始终不通，通常是服务商不支持从你的网络直连住宅（跨境 SOCKS5 常受干扰），可以返回「连接方式」改用链式代理，或先使用直连（只经跳板）。", "Check the Overseas group's residential latency on Clash Verge's Proxies page. If it never connects, the provider usually does not accept direct connections from your network (cross-border SOCKS5 often meets interference); go back to Connection and use Chained, or Direct (through the jump only) for now."),
                L.T("首次下载需要几十秒，请稍候。没下载成功时，ClashGuard 每 30 秒让内核重新下载一次，失败原因显示在上面；也可以在 Clash Verge 的「规则」页手动更新。",
                    "The first download takes some tens of seconds. If it fails, ClashGuard has the core download them again every 30 seconds and shows the reason above; you can also update them on Clash Verge's Rules page."),
            };
            bool told = false;
            for (int i = 0; i < ok.Length; i++)
            {
                string name = _p4Names[i];
                if (i == 4 && !r.Egress && r.EgressDetail.Length > 0) name += L.T("：", ": ") + r.EgressDetail;
                if (i == 5 && !r.Rules && r.RulesDetail.Length > 0) name += L.T("：", ": ") + r.RulesDetail;
                if (!ok[i] && !told)
                {
                    name += "\n" + (others.Count > 0 ? string.Join(L.T("、", ", "), others) + L.T(" 仍在运行并占用网络。请按下面的提示先将其关闭。", " is still running and holds the network. Close it as described below first.")
                        : !r.Gui ? L.T("Clash Verge 没有打开：刚写入的配置要等它打开后才生效。请点击上方的「打开 Clash Verge」。", "Clash Verge is not open: the profile just written takes effect only once it starts. Click Open Clash Verge above.")
                        : fix[i]);
                    told = true;
                }
                SetCheck(_p4Checks[i], ok[i], name);
            }
            string hint = "";
            if (!r.All && others.Count > 0)
                hint = string.Join(L.T("、", ", "), others) + L.T(" 仍在运行，它的虚拟网卡和系统代理会占用 Clash Verge 的网络，导致规则集无法下载、外网无法连通。", " is still running; its virtual adapter and system proxy take Clash Verge's network, so rule sets cannot download and overseas access fails. ") +
                       L.T("请点击下面的「关闭这些程序」，或右键它的托盘图标选择「退出」（v2rayN 是右下角的 V 字图标）。", "Click Close these programs below, or right-click its tray icon and choose Quit (v2rayN is the V icon at the bottom right).");
            _p4Hint.Set(hint.Length > 0 ? Mark.Info : Mark.None, hint);
            _p4StopOthers.Visible = hint.Length > 0;
            // Still failing after 45 seconds of checks: offer the diagnostics.
            if (r.All) _p4FailSince = null;
            else if (_p4FailSince == null) _p4FailSince = DateTime.Now;
            _p4Help.Visible = !r.All && (DateTime.Now - _p4FailSince.Value).TotalSeconds >= 45;
            _p4Ok = r.All;
            UpdateButtons();
        }

        // ------------------------------------------------------------ 5. deploy

        Control BuildDeploy()
        {
            FlowLayoutPanel p = Page();
            Section what = Card(L.T("开启断网保护", "Turn protection on"), L.T("会弹出一次管理员确认（UAC），约需 1-2 分钟。", "Windows asks for administrator approval (UAC) once; about 1-2 minutes."));
            what.Add(Para(L.T("将执行以下操作：停止 v2rayN / sing-box、清除系统代理 → 备份客户端配置 → 设置浏览器 WebRTC（Chrome、Edge、Firefox）→ 断网保护（WFP 过滤规则：只放行 TUN、代理内核、局域网和你指定的直连程序，其余一律拦截，开机即生效；不修改 Windows 防火墙）→ 自愈任务 → 普通验收 1-9。", "What happens: stop v2rayN / sing-box, clear the system proxy → back up the client profile → set browser WebRTC (Chrome, Edge, Firefox) → protection (WFP filters that let only TUN, the proxy core, the LAN and your direct programs through and block everything else, in effect from boot; the Windows firewall is not changed) → watchdog → acceptance 1-9."), true, false, what.ContentWidth));
            var safe = new StatusLine(what.ContentWidth) { AutoHide = false };
            safe.Set(Mark.Ok, L.T("任何一步失败都会自动回滚，网络保持可用。", "If any step fails, it rolls back by itself, and the network stays usable."));
            what.Add(safe);
            _p5Deploy = Btn(L.T("开始部署", "Start setup"), (s, e) => Deploy(), ButtonKind.Primary, Theme.GlyphShield);
            _p5Deploy.Margin = Ui.Pad(0, 8, 0, 4);
            what.Add(_p5Deploy);
            _p5Status = new StatusLine(what.ContentWidth) { Margin = Ui.Pad(0, 10, 0, 0), QuietTail = true };
            _p5Status.Set(null, "");
            what.Add(_p5Status);
            _p5Help = HelpBox(what.ContentWidth);
            what.Add(_p5Help);
            p.Controls.Add(what);
            return p;
        }

        void Deploy()
        {
            _busy = true;
            _p5Deploy.Enabled = false;
            UpdateButtons();
            _p5Status.Set(Mark.Wait, L.T("正在部署，进度请查看执行窗口…", "Setting up; the run window shows the progress…"));
            _p5Help.Visible = false;
            bool started = Run(ScriptAction.On(ModeArg), DeployDone);
            if (!started)
            {
                _busy = false;
                _p5Deploy.Enabled = true;
                _p5Status.Set(Mark.Warn, L.T("无法开始：另一个操作仍在运行\n请等它完成（见执行窗口）后，再次点击「开始部署」。", "Cannot start: another task is still running\nWait for it to finish (see the run window), then click Start setup again."));
                UpdateButtons();
            }
        }

        void DeployDone(int? code)
        {
            _busy = false;
            _p5Deploy.Enabled = true;
            if (code == 0)
            {
                _deployed = true;
                _p5Status.Set(Mark.Ok, L.T("部署完成，普通验收 1-9 全部通过。", "Setup is done, and acceptance 1-9 passed."));
                UpdateButtons();
                Go(6);
                return;
            }
            if (code == null) _p5Status.Set(Mark.Warn, L.T("未开始：管理员确认（UAC）中未选择「是」\n请再次点击「开始部署」，弹出确认时选择「是」。", "Not started: Yes was not chosen when Windows asked for approval (UAC)\nClick Start setup again and choose Yes when asked."));
            else
            {
                _p5Status.Set(Mark.Fail, L.T("部署未全部成功（退出码 ", "Setup did not fully succeed (exit code ") + code + L.T("）\n执行窗口中标红的即为未通过的项目。如果只是个别验收项未通过，保护可能已经开启，可在主界面确认；修正后请再次点击「开始部署」。", ")\nThe items in red in the run window failed. If only a few acceptance checks failed, protection may be on already; confirm it in the main window. After fixing, click Start setup again."));
                _p5Help.Visible = true;
            }
            UpdateButtons();
        }

        // ------------------------------------------------------------ 6. done

        Control BuildDone()
        {
            FlowLayoutPanel p = Page();
            var ok = new Callout(_cw);
            ok.Set(Mark.Ok, L.T("断网保护已开启。代理断开时会自动断网，不会泄漏真实 IP。", "Protection is on. The network is cut when the proxy drops, so the real IP does not leak."));
            p.Controls.Add(ok);
            _p6Jump = new Callout(_cw) { Visible = false };
            _p6Jump.Set(Mark.Info, L.T("当前为直连（只经跳板），网站看到的是跳板的 IP。之后有了住宅：在主界面「管理节点」→「住宅出口」中粘贴住宅信息，点击「添加为新出口」，再点击「保存并生效」，即可变为链式代理：本机 → 跳板 → 住宅 → 网站。", "It is Direct now (through the jump only), so sites see the jump's IP. Once you have a residential: paste it under Nodes → Residential exits in the main window, click Add as new exit and then Save and apply, and it becomes Chained: PC → jump → residential → site."));
            p.Controls.Add(_p6Jump);

            Section next = Card(L.T("后续事项", "What's next"));
            next.Add(Para(
                L.T("• 右下角的盾牌显示为绿色 √ 即表示保护中；单击可打开主界面查看出口 IP。\n", "• A green ✓ shield at the bottom right means protected; click it to open the main window and see the exit IP.\n") +
                L.T("• 桌面上新增了「ClashGuard 恢复网络」：无法上网且托盘程序无法打开时，双击它并在 UAC 中选择「是」。\n", "• The Desktop now has \"ClashGuard 恢复网络\": if you cannot get online and the tray program will not open, double-click it and choose Yes in UAC.\n") +
                L.T("• 重新启动一次 Chrome、Edge 和 Firefox，WebRTC 防泄漏设置才会生效。\n", "• Restart Chrome, Edge and Firefox once for the WebRTC leak settings to take effect.\n") +
                L.T("• 建议将应急说明拍照保存到手机。", "• Take a photo of the emergency guide with your phone."), false, false, next.ContentWidth));
            next.Add(Btn(L.T("打开应急说明", "Open the emergency guide"), (s, e) =>
            {
                string f = Paths.RootDir == null ? null : Path.Combine(Paths.RootDir, "docs", L.T("emergency.md", "emergency.en.md"));
                if (f == null || !File.Exists(f)) return;
                try { Process.Start("notepad.exe", "\"" + f + "\""); } catch (Exception ex) { App.Log("open emergency: " + ex.Message); }
            }, ButtonKind.Secondary, Theme.GlyphHelp));
            p.Controls.Add(next);

            Section more = Card(L.T("可选：破坏性验收 1-3", "Optional: disruptive acceptance 1-3"), L.T("用于确认代理失效时不会泄漏真实 IP：依次模拟出口失效、停止代理服务、退出 Clash Verge 界面。期间会短暂断网，每项结束后自动恢复，约需 2-5 分钟。", "Confirms the real IP does not leak when the proxy fails: a dead exit, a stopped proxy service and a closed Clash Verge window, one after another. The network drops for short spells and comes back after each; about 2-5 minutes."));
            more.Add(Btn(L.T("运行破坏性验收", "Run the disruptive acceptance"), (s, e) => Run(ScriptAction.Disruptive(), null), ButtonKind.Secondary, Theme.GlyphTasks));
            p.Controls.Add(more);
            return p;
        }
    }
}
