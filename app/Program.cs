using System;
using System.IO;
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
            // No UI; used by maintainers and AI agents to read what the tray would show.
            if (args.Length >= 2 && args[0] == "--selftest") return SelfTest(args[1]);

            // ClashGuard.exe --make-profile <input.txt> <out.yaml>: build a profile without installing it.
            // input.txt lines: mode=chain|direct, jump=<share link> (0-2), residential=<host:port:user:pass>
            if (args.Length >= 3 && args[0] == "--make-profile") return MakeProfile(args[1], args[2]);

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

            // ClashGuard.exe --preview-wizard <page 0-6>: show the wizard without running anything.
            if (args.Length >= 2 && args[0] == "--preview-wizard")
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                int page;
                int.TryParse(args[1], out page);
                Application.Run(WizardForm.Preview(page));
                return 0;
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
                bool chain = true;
                var jumps = new System.Collections.Generic.List<JumpNode>();
                Residential res = null;
                foreach (string raw in File.ReadAllLines(input))
                {
                    string line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (line.Length == 0 || line.StartsWith("#") || eq < 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant(), v = line.Substring(eq + 1).Trim();
                    if (k == "mode") chain = v != "direct";
                    else if (k == "jump") jumps.Add(LinkParser.ParseJump(v));
                    else if (k == "residential") res = LinkParser.ParseResidential(v);
                }
                if (res == null) throw new FormatException("missing residential=");
                File.WriteAllText(output, ProfileBuilder.Build(chain, jumps, res), new System.Text.UTF8Encoding(false));
                return 0;
            }
            catch (Exception e)
            {
                try { File.WriteAllText(output + ".error.txt", e.Message); } catch { }
                return 1;
            }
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
                sb.AppendLine("firewall_block=" + l.FirewallBlock + " detail=" + l.FirewallDetail + " guard_rules=" + l.GuardRules + " other_allow=" + l.OtherOutboundAllow +
                              " source=" + l.FirewallSource + (l.FirewallError != null ? " error=" + l.FirewallError : ""));
                sb.AppendLine("tun=" + l.TunUp + " svc_installed=" + l.ServiceInstalled + " svc_running=" + l.ServiceRunning + " client=" + l.ClientRunning);
                sb.AppendLine("watchdog_last=" + l.WatchdogLast + " failed=" + l.WatchdogFailed + " stale=" + Probe.WatchdogStale(l));
                sb.AppendLine("domestic ok=" + x.Domestic.Ok + " ip=" + x.Domestic.Ip + " where=" + x.Domestic.Where + " err=" + x.Domestic.Error);
                sb.AppendLine("overseas ok=" + x.Overseas.Ok + " ip=" + x.Overseas.Ip + " country=" + x.Overseas.Country + " err=" + x.Overseas.Error);
                sb.AppendLine("leak=" + Probe.IsLeak(x));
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

        static void Crash(Exception e)
        {
            App.Log("crash: " + e);
            try
            {
                MessageBox.Show("ClashGuard 出错了：" + (e == null ? "未知错误" : e.Message) + "\n\n详情记在 " + App.LogPath +
                                "\n断网保护本身不受影响（它由系统计划任务维持）。",
                    "ClashGuard", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        }
    }
}
