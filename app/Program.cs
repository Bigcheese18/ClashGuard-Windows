using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ClashGuard
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            // ClashGuard.exe --selftest <file>: write one status check to a file and exit.
            // No UI; used by maintainers and scripts to read what the tray would show.
            if (args.Length >= 2 && args[0] == "--selftest") return SelfTest(args[1]);

            // ClashGuard.exe --stun-selftest <out.txt>: the STUN parser against RFC 5769's samples
            // (no network). Writes "PASS ..." or "FAIL ..."; exit code 0 or 1.
            if (args.Length >= 2 && args[0] == "--stun-selftest")
            {
                string r = Stun.SelfTest();
                File.WriteAllText(args[1], r, new System.Text.UTF8Encoding(false));
                return r.StartsWith("PASS", StringComparison.Ordinal) ? 0 : 1;
            }

            // ClashGuard.exe --sign-selftest <out.txt>: the release signature checks with a throwaway key
            // (no network). Writes "PASS ..." or "FAIL ..."; exit code 0 or 1.
            if (args.Length >= 2 && args[0] == "--sign-selftest")
            {
                string r = ReleaseSignature.SelfTest();
                File.WriteAllText(args[1], r, new System.Text.UTF8Encoding(false));
                return r.StartsWith("PASS", StringComparison.Ordinal) ? 0 : 1;
            }

            // ClashGuard.exe --verify-release <ClashGuard-vX.Y.Z.zip> <its .sig> [<public key .xml>]: what the
            // updater would decide about this zip (the built-in key unless one is given). Exit 0 valid, 1 not.
            if (args.Length >= 3 && args[0] == "--verify-release")
            {
                try
                {
                    var key = args.Length >= 4 ? ReleaseSignature.ParseXml(File.ReadAllText(args[3])) : ReleaseSignature.PublicKey;
                    return ReleaseSignature.Verify(Path.GetFileName(args[1]), ReleaseSignature.Sha256File(args[1]), File.ReadAllText(args[2]), key) ? 0 : 1;
                }
                catch { return 1; }
            }

            // ClashGuard.exe --folder-acl <dir> <out.txt>: who else can change <dir>, and whether
            // harden_appdir.ps1 would fix it ("writers=a|b" and "refuse=..." lines).
            if (args.Length >= 3 && args[0] == "--folder-acl")
            {
                FolderAcl.Result r = FolderAcl.Check(args[1]);
                File.WriteAllText(args[2], "writers=" + string.Join("|", r.Writers) + "\r\nrefuse=" + (r.Refuse ?? "") +
                    (r.Error != null ? "\r\nerror=" + r.Error : ""), new System.Text.UTF8Encoding(false));
                return r.Error == null ? 0 : 1;
            }

            // ClashGuard.exe --make-profile <input.txt> <out.yaml>: build a profile without installing it.
            // input.txt lines: mode=chain|direct|jump, jump=<share link> (0-2), residential=<host:port:user:pass> (not with mode=jump)
            if (args.Length >= 3 && args[0] == "--make-profile") return MakeProfile(args[1], args[2]);

            // ClashGuard.exe --edit-profile <ops.txt> <in.yaml> <out.yaml>: run the node manager's edits
            // without touching Clash Verge. ops.txt lines: add-jump=<link>, remove-jump=<name>,
            // exit=<host:port:user:pass> (replaces the first exit), add-exit=<residential>,
            // remove-exit=<name>, replace-exit=<name> | <residential>, add-route=<host>,
            // remove-route=<host>, jump-only=1|0 (the jump group in the exit group: 「只用跳板」, or not),
            // to-direct=1, to-chain=<link>[ | <link>...]. Writes <out>.summary.txt
            // (no credentials, addresses masked) or <out>.error.txt.
            if (args.Length >= 4 && args[0] == "--edit-profile") return EditProfile(args[1], args[2], args[3]);

            // ClashGuard.exe --forget-selected <profiles.yaml> <group>: drops Clash Verge's recorded
            // selection of <group> from the current profile item of a copy of profiles.yaml (what
            // 「用这个」 does to the real one). Writes <profiles.yaml>.result.txt.
            if (args.Length >= 3 && args[0] == "--forget-selected") return ForgetSelected(args[1], args[2]);

            // ClashGuard.exe --core-log <latest.log> <yyyy-MM-dd HH:mm:ss> <out.txt>: what a Clash Verge log
            // says about starting the core since that time (0 nothing, 1 started, 2 failed, 3 gave up)
            // and the old core's process id it names, as "state=N pid=M".
            if (args.Length >= 4 && args[0] == "--core-log")
            {
                int pid;
                DateTime since = DateTime.ParseExact(args[2], "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                int state = Verge.CoreLogState(Verge.ReadLog(args[1]), since, out pid);
                File.WriteAllText(args[3], "state=" + state + " pid=" + pid, new System.Text.UTF8Encoding(false));
                return 0;
            }

            // ClashGuard.exe --exit-watch <in.txt> <out.txt>: feeds the exit-IP change logic one check per
            // line ("<ip> <country> <0|1 switching in 管理节点>") and writes one event per line.
            if (args.Length >= 3 && args[0] == "--exit-watch") return ExitWatchTest(args[1], args[2]);

            // ClashGuard.exe --update-selftest <outdir>: the whole update path against the latest release,
            // whatever its version: check, download, verify, unpack, and copy it over this folder once
            // this process exits; the copied exe then renders --preview-glyphs into <outdir>\started.png.
            // For a scratch copy of the program only (it replaces the folder it runs from).
            if (args.Length >= 2 && args[0] == "--update-selftest") return UpdateSelfTest(args[1]);

            // ClashGuard.exe --preview-nodes <profile.yaml> [<out.png> [ops.txt]]: the node manager
            // without the tray; never writes. With a png path it renders one screenshot and exits.
            if (args.Length >= 2 && args[0] == "--preview-nodes") return PreviewNodes(args);

            // ClashGuard.exe --diagnostics <dir>: write the diagnostics zip into <dir> and exit.
            if (args.Length >= 2 && args[0] == "--diagnostics")
            {
                try
                {
                    LocalState l = Probe.Local();
                    ExitState x = Probe.Exits();
                    Diagnostics.Export(l, x, Probe.Evaluate(l, x, 0), args[1]);
                    return 0;
                }
                catch (Exception e)
                {
                    try { File.WriteAllText(Path.Combine(args[1], "diagnostics-error.txt"), e.ToString()); } catch { }
                    return 1;
                }
            }

            // ClashGuard.exe --preview-wizard <page 0-6> [<out.png>] [chain|direct|jump|resume]: show the
            // wizard without running anything; with a png path it renders one screenshot and exits.
            if (args.Length >= 2 && args[0] == "--preview-wizard")
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                int page;
                int.TryParse(args[1], out page);
                if (args.Length >= 3) return Previews.Shot(WizardForm.Preview(page, args.Length >= 4 ? args[3] : null), args[2]);
                Application.Run(WizardForm.Preview(page));
                return 0;
            }

            // Screenshots with sample data (nothing runs): --preview-status <png> [state] [WxH] (states in Previews.Status),
            // --preview-run <png> [running|pass|fail|off], --preview-menu <png>, --preview-glyphs <png>.
            if (args.Length >= 2 && (args[0] == "--preview-status" || args[0] == "--preview-run" || args[0] == "--preview-menu" || args[0] == "--preview-glyphs" ||
                                     args[0] == "--preview-dialog"))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string state = args.Length >= 3 ? args[2] : "";
                if (args[0] == "--preview-dialog") return Previews.Dialog(args[1], state);
                if (args[0] == "--preview-status")
                    return Previews.Status(args[1], state, args.Length >= 4 ? args[3] : null, args.Length >= 5 ? args[4] : null, args.Length >= 6 ? args[5] : null);
                if (args[0] == "--preview-run") return Previews.Runner(args[1], state);
                if (args[0] == "--preview-menu") return Previews.Menu(args[1]);
                return Previews.Glyphs(args[1]);
            }

            // ClashGuard.exe --run <off|on|restore|acceptance>: open just the runner window.
            if (args.Length >= 2 && args[0] == "--run")
            {
                ScriptAction a = args[1] == "off" ? ScriptAction.Off() : args[1] == "on" ? ScriptAction.On() :
                                 args[1] == "restore" ? ScriptAction.Restore() : args[1] == "acceptance" ? ScriptAction.Acceptance() : null;
                if (a == null) return 64;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var form = new RunnerForm(a);
                Application.Run(form);
                return form.ExitCode ?? 1223;
            }

            // ClashGuard.exe --wfp-remove: the last resort when off.ps1 cannot run (PowerShell or its
            // C# compiler blocked): stops the watchdog and removes the WFP kill switch filters with
            // the code compiled into this exe. Asks for admin rights (UAC) itself.
            if (args.Length >= 1 && args[0] == "--wfp-remove") return WfpRemove();

            // ClashGuard.exe --relaunch <pid>: started by 设置 → 语言's restart. Waits for the old
            // instance to exit (it holds the tray mutex), then runs as the tray.
            if (args.Length >= 2 && args[0] == "--relaunch")
            {
                int pid;
                if (int.TryParse(args[1], out pid))
                {
                    try { using (var old = System.Diagnostics.Process.GetProcessById(pid)) old.WaitForExit(15000); }
                    catch { } // gone already
                }
                args = new string[0];
            }

            // An unknown or malformed switch must never fall through to tray mode
            // (first run would set autostart and create the desktop shortcut).
            if (args.Length > 0 && args[0].StartsWith("--")) return 64;

            bool created;
            using (var mutex = new Mutex(true, @"Local\ClashGuardTray", out created))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ClashGuardShow"))
            {
                if (!created)
                {
                    // Already running: ask that instance to open its panel.
                    show.Set();
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => Crash(e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Crash(e.ExceptionObject as Exception);

                string marker = Path.Combine(Paths.DataDir, "first-run.done");
                bool firstRun = !File.Exists(marker);
                App.Log("start " + App.Version + " scripts=" + (Paths.ScriptsDir ?? "none") + " firstRun=" + firstRun);
                try { if (firstRun) File.WriteAllText(marker, DateTime.Now.ToString("o")); } catch { }

                Application.Run(new TrayApp(show, firstRun));
                GC.KeepAlive(mutex);
                return 0;
            }
        }

        static int MakeProfile(string input, string output)
        {
            try
            {
                bool chain = true, jumpOnly = false;
                var jumps = new System.Collections.Generic.List<JumpNode>();
                Residential res = null;
                foreach (string raw in File.ReadAllLines(input))
                {
                    string line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (line.Length == 0 || line.StartsWith("#") || eq < 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant(), v = line.Substring(eq + 1).Trim();
                    if (k == "mode") { chain = v != "direct"; jumpOnly = v == "jump"; }
                    else if (k == "jump") jumps.Add(LinkParser.ParseJump(v));
                    else if (k == "residential") res = LinkParser.ParseResidential(v);
                }
                // mode=jump: 只用跳板, no residential
                if (jumpOnly && res != null) throw new FormatException("mode=jump takes no residential=");
                if (!jumpOnly && res == null) throw new FormatException("missing residential=");
                File.WriteAllText(output, ProfileBuilder.Build(chain, jumps, res), new System.Text.UTF8Encoding(false));
                return 0;
            }
            catch (Exception e)
            {
                try { File.WriteAllText(output + ".error.txt", e.Message); } catch { }
                return 1;
            }
        }

        static int EditProfile(string opsFile, string input, string output)
        {
            try
            {
                var ed = ProfileEditor.Load(input);
                foreach (string raw in File.ReadAllLines(opsFile))
                {
                    string line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (line.Length == 0 || line.StartsWith("#") || eq < 0) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    if (k == "add-jump") ed.AddJump(LinkParser.ParseJump(v));
                    else if (k == "remove-jump") ed.RemoveJump(v);
                    else if (k == "exit") ed.ReplaceExit(LinkParser.ParseResidential(v));
                    else if (k == "add-exit") ed.AddExit(LinkParser.ParseResidential(v));
                    else if (k == "remove-exit") ed.RemoveExit(v);
                    else if (k == "replace-exit")
                    {
                        int bar = v.IndexOf(" | ", StringComparison.Ordinal);
                        if (bar < 0) throw new FormatException("replace-exit=<name> | <residential>");
                        ed.ReplaceExit(v.Substring(0, bar).Trim(), LinkParser.ParseResidential(v.Substring(bar + 3)));
                    }
                    else if (k == "add-route") ed.AddRoute(v);
                    else if (k == "remove-route") ed.RemoveRoute(v);
                    else if (k == "jump-only") { if (v == "0") ed.RemoveJumpOnlyOption(); else ed.AddJumpOnlyOption(); }
                    else if (k == "to-direct") ed.SwitchToDirect();
                    else if (k == "to-chain") ed.SwitchToChain(v.Split(new[] { " | " }, StringSplitOptions.RemoveEmptyEntries).Select(LinkParser.ParseJump).ToList());
                    else if (k == "udp-guard") ed.AddUdpGuard();
                    else if (k != "check") throw new FormatException("unknown op " + k);
                }
                if (ed.Problem != null) throw new InvalidOperationException(ed.Problem);
                File.WriteAllBytes(output, ed.ToBytes());
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("mode=" + (ed.NoResidential ? "jump" : ed.Chain ? "chain" : "direct"));
                sb.AppendLine("exitGroup=" + ed.ExitGroup + " exitName=" + ed.ExitName);
                sb.AppendLine("exit=" + Mask(ed.ExitHost) + ":" + ed.ExitPort + " user=" + (string.IsNullOrEmpty(ed.ExitUser) ? "none" : "set"));
                sb.AppendLine("exits=" + string.Join(",", ed.Exits.Select(x => x.Name + "(" + Mask(x.Host) + ":" + x.Port + ")")));
                sb.AppendLine("exitMembers=" + string.Join(",", ed.ExitMembers) + " jumpOnly=" + (ed.JumpOnlyOption ? "yes" : "no") +
                              (ed.LegacyJumpExits.Count > 0 ? " legacy=" + string.Join(",", ed.LegacyJumpExits) : ""));
                sb.AppendLine("jumpGroup=" + ed.JumpGroup + (ed.JumpProblem != null ? " problem=" + ed.JumpProblem : ""));
                sb.AppendLine("jumps=" + string.Join(",", ed.Jumps.Select(j => j.Name + "(" + (j.Dead ? "dead" : j.Type) + ")")));
                sb.AppendLine("routes=" + string.Join(",", ed.Routes.Select(r => Mask(r.Host) + (r.IsExit ? "(exit)" : ""))));
                sb.AppendLine("proxies=" + string.Join(",", ed.ProxyNames));
                sb.AppendLine("groups=" + string.Join(",", ed.GroupNames));
                sb.AppendLine("udpGuard=" + (ed.UdpGuardMissing ? "missing" : "ok"));
                sb.AppendLine("changes=" + ed.Changes.Count);
                File.WriteAllText(output + ".summary.txt", sb.ToString(), new System.Text.UTF8Encoding(false));
                return 0;
            }
            catch (Exception e)
            {
                try { File.WriteAllText(output + ".error.txt", e.Message, new System.Text.UTF8Encoding(false)); } catch { }
                return 1;
            }
        }

        static int ForgetSelected(string file, string group)
        {
            try
            {
                bool unknown;
                string before = Verge.RecordedSelection(group, out unknown, file);
                bool removed = Verge.ForgetRecordedSelection(group, file);
                string after = Verge.RecordedSelection(group, out unknown, file);
                File.WriteAllText(file + ".result.txt", "before=" + (before ?? "(none)") + " removed=" + removed +
                    " after=" + (after ?? "(none)") + " unknown=" + unknown, new System.Text.UTF8Encoding(false));
                return 0;
            }
            catch (Exception e)
            {
                try { File.WriteAllText(file + ".result.txt", "error=" + e.Message, new System.Text.UTF8Encoding(false)); } catch { }
                return 1;
            }
        }

        static int ExitWatchTest(string input, string output)
        {
            try
            {
                var w = new ExitWatch();
                var sb = new System.Text.StringBuilder();
                foreach (string raw in File.ReadAllLines(input))
                {
                    string[] p = raw.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length < 3) continue;
                    ExitEvent ev = w.Observe(p[0], p[1], p[2] == "1");
                    sb.AppendLine(ev + (ev == ExitEvent.Changed || ev == ExitEvent.ChangedExpected ? " " + w.PrevIp + "->" + w.LastIp : ""));
                }
                sb.AppendLine("last=" + w.LastIp + " " + w.LastCountry);
                File.WriteAllText(output, sb.ToString(), new System.Text.UTF8Encoding(false));
                return 0;
            }
            catch (Exception e)
            {
                try { File.WriteAllText(output, "error=" + e.Message, new System.Text.UTF8Encoding(false)); } catch { }
                return 1;
            }
        }

        static string Mask(string host)
        {
            if (string.IsNullOrEmpty(host)) return "";
            if (ProfileEditor.IsIPv4(host)) { string[] p = host.Split('.'); return p[0] + ".x.x." + p[3]; }
            int d = host.IndexOf('.');
            return d > 0 ? "*" + host.Substring(d) : "*";
        }

        static int PreviewNodes(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            NodesForm f = NodesForm.Preview(args[1]);
            if (args.Length < 3)
            {
                Application.Run(f);
                return 0;
            }
            return Previews.Shot(f, args[2], () => { if (args.Length >= 4) f.PreviewEdits(File.ReadAllLines(args[3])); });
        }

        static int WfpRemove()
        {
            var me = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent());
            if (!me.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, "--wfp-remove")
                    { UseShellExecute = true, Verb = "runas" });
                    return 0;
                }
                catch (Exception e)
                {
                    MessageBox.Show(L.T("需要管理员权限才能删除断网保护规则（", "Removing the protection filters needs administrator rights (") + e.Message + L.T("）。", ")."), "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 1;
                }
            }
            string msg;
            int code = 0;
            try
            {
                // The watchdog would put the filters back within a minute: stand it down first.
                Directory.CreateDirectory(Paths.GuardDir);
                File.WriteAllText(Paths.OffFlag, "");
                foreach (string task in new[] { "ClashGuard", "ClashGuardRepair" })
                {
                    using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("schtasks.exe", "/Delete /TN " + task + " /F")
                    { UseShellExecute = false, CreateNoWindow = true }))
                        p.WaitForExit(15000);
                }
                int n = ClashGuardWfp.Guard.Remove();
                ClashGuardWfp.State s = ClashGuardWfp.Guard.Read();
                bool gone = s.Known && !s.SubLayer && s.Filters == 0 && s.BootFilters == 0;
                if (!gone) code = 1;
                msg = gone ? L.T("断网保护已关闭：删除了 ", "Protection is off: removed ") + n + L.T(" 条 WFP 过滤规则，自愈任务也已停掉。\n要重新开启，在 ClashGuard 里打开「断网保护」开关。", " WFP filters and stopped the watchdog.\nTo turn it back on, switch Protection on in ClashGuard.")
                           : L.T("删除了 ", "Removed ") + n + L.T(" 条，但还有残留：", ", but some are left: ") + s;
            }
            catch (Exception e)
            {
                code = 1;
                msg = L.T("删除断网保护规则失败：", "Could not remove the protection filters: ") + e.Message;
            }
            MessageBox.Show(msg, "ClashGuard", MessageBoxButtons.OK, code == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Error);
            return code;
        }

        static int SelfTest(string outFile)
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                LocalState l = Probe.Local();
                long localMs = sw.ElapsedMilliseconds;
                ExitState x = Probe.Exits();
                Verdict v = Probe.Evaluate(l, x, x.Overseas.Ok ? 0 : 2);
                sb.AppendLine("version=" + App.Version + " scripts=" + (Paths.ScriptsDir ?? "none"));
                sb.AppendLine("local_ms=" + localMs + " total_ms=" + sw.ElapsedMilliseconds);
                sb.AppendLine("deployed=" + l.Deployed + " restore=" + l.RestoreAvailable + " offflag=" + l.OffFlag);
                sb.AppendLine("killswitch_on=" + l.KillSwitchOn + " wfp=" + l.Wfp + " legacy_firewall=" + l.LegacyFirewall);
                sb.AppendLine("firewall_block=" + l.FirewallBlock + " detail=" + l.FirewallDetail + " guard_rules=" + l.GuardRules + " other_allow=" + l.OtherOutboundAllow +
                              " source=" + l.FirewallSource + (l.FirewallError != null ? " error=" + l.FirewallError : ""));
                sb.AppendLine("tun=" + l.TunUp + " svc_installed=" + l.ServiceInstalled + " svc_running=" + l.ServiceRunning + " client=" + l.ClientRunning);
                sb.AppendLine("watchdog_last=" + l.WatchdogLast + " failed=" + l.WatchdogFailed + " stale=" + Probe.WatchdogStale(l));
                sb.AppendLine("folder=" + FolderAcl.Describe(l.Folder) + " direct=" + l.DirectApps.Count + " direct_missing=" + l.MissingDirectApps.Count);
                sb.AppendLine("paused=" + l.Paused + " pause_until=" + (l.PauseUntil.HasValue ? l.PauseUntil.Value.ToString("yyyy-MM-dd HH:mm:ss") : "") +
                              " verge=" + l.VergeVersion + " lang=" + (L.English ? "en" : "zh") + " lang_choice=" + L.Choice);
                sb.AppendLine("other_clients=" + string.Join(",", l.OtherClients) + " foreign_proxy=" + (l.ForeignProxy ?? ""));
                sb.AppendLine("domestic ok=" + x.Domestic.Ok + " ip=" + x.Domestic.Ip + " where=" + x.Domestic.Where + " err=" + x.Domestic.Error);
                sb.AppendLine("overseas ok=" + x.Overseas.Ok + " ip=" + x.Overseas.Ip + " country=" + x.Overseas.Country + " err=" + x.Overseas.Error);
                sb.AppendLine("leak=" + Probe.IsLeak(x));
                if (x.Claude != null)
                    sb.AppendLine("claude ok=" + x.Claude.Ok + " ip=" + x.Claude.Ip + " country=" + x.Claude.Country + " err=" + x.Claude.Error + " leak=" + Probe.ClaudeLeak(x));
                if (x.Type != null)
                    sb.AppendLine("type ok=" + x.Type.Ok + " ip=" + x.Type.Ip + " hosting=" + x.Type.Hosting + " proxy=" + x.Type.Proxy + " mobile=" + x.Type.Mobile +
                                  " as=" + x.Type.As + " err=" + x.Type.Error);
                if (x.Pure != null)
                    sb.AppendLine("ippure ok=" + x.Pure.Ok + " ip=" + x.Pure.Ip + " for=" + x.Pure.ForIp + " score=" + x.Pure.Score +
                                  " residential=" + x.Pure.Residential + " broadcast=" + x.Pure.Broadcast + " as=AS" + x.Pure.Asn + " " + x.Pure.AsOrg +
                                  " where=" + x.Pure.Place + " " + x.Pure.CountryCode + " err=" + x.Pure.Error);
                if (x.Trust != null)
                    sb.AppendLine("netcoffee ok=" + x.Trust.Ok + " for=" + x.Trust.ForIp + " trust=" + x.Trust.Score + " residential=" + x.Trust.Residential +
                                  " datacenter=" + x.Trust.Datacenter + " flags=" + string.Join(",", x.Trust.Flags) + " as=AS" + x.Trust.Asn + " " + x.Trust.AsOrg +
                                  " cc=" + x.Trust.CountryCode + " err=" + x.Trust.Error);
                string concern = Probe.QualityConcern(x);
                if (concern != null) sb.AppendLine("quality_concern=" + concern);
                if (x.Udp != null)
                    foreach (StunReply r in x.Udp.Domestic.Concat(x.Udp.Overseas))
                        sb.AppendLine("stun " + r.Server + " mapped=" + r.Mapped + " err=" + r.Error);
                StunReply udpLeak = Probe.UdpLeak(x);
                sb.AppendLine("udp_leak=" + (udpLeak != null) + (udpLeak != null ? " server=" + udpLeak.Server : ""));
                sb.AppendLine("verdict=" + v.State + " severity=" + v.Severity);
                sb.AppendLine("headline=" + v.Headline);
                sb.AppendLine("advice=" + v.Advice.Replace("\n", " / "));
                File.WriteAllText(outFile, sb.ToString(), new System.Text.UTF8Encoding(false));
                return v.Severity == Severity.Bad ? 2 : 0;
            }
            catch (Exception e)
            {
                File.WriteAllText(outFile, sb + "\nERROR " + e, new System.Text.UTF8Encoding(false));
                return 1;
            }
        }

        static int UpdateSelfTest(string outDir)
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                Release r = Updater.Latest();
                sb.AppendLine("tag=" + r.Tag + " version=" + r.Version + " newer=" + Updater.IsNewer(r));
                sb.AppendLine("zip=" + r.ZipName + " size=" + r.ZipSize + " sha256=" + (r.Sha256 ?? "(none)"));
                sb.AppendLine("summary:\n" + Updater.Summary(r));
                string why = Updater.CannotReplace();
                sb.AppendLine("cannotReplace=" + (why ?? "null"));
                string folder = Updater.Download(r, (got, total) => { }, () => false);
                sb.AppendLine("unpacked=" + folder);
                if (why == null) Updater.Apply(folder, r, "--preview-glyphs \"" + Path.Combine(outDir, "started.png") + "\"");
                sb.AppendLine("applied=" + (why == null));
                File.WriteAllText(Path.Combine(outDir, "selftest.txt"), sb.ToString(), new System.Text.UTF8Encoding(false));
                return 0;
            }
            catch (Exception e)
            {
                File.WriteAllText(Path.Combine(outDir, "selftest.txt"), sb + "\nERROR " + e, new System.Text.UTF8Encoding(false));
                return 1;
            }
        }

        static void Crash(Exception e)
        {
            App.Log("crash: " + e);
            try
            {
                Dialog.Show((e == null ? L.T("未知错误", "Unknown error") : e.Message) + L.T("\n\n详情记在 ", "\n\nDetails are in ") + App.LogPath +
                                L.T("\n断网保护本身不受影响（它由系统计划任务维持）。", "\nProtection itself is not affected (a system task keeps it in place)."),
                    L.T("ClashGuard · ClashGuard 出错了", "ClashGuard · Something went wrong"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        }
    }
}
