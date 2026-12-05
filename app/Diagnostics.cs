using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ClashGuard
{
    /// <summary>
    /// Builds a zip a user can attach to a GitHub issue. Works offline and without
    /// admin. Never includes profiles; scrubs credentials, node addresses, the user
    /// and machine name, and masks public IPs to their first two octets.
    /// </summary>
    static class Diagnostics
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public static string Export(LocalState local, ExitState exits, Verdict verdict, string outDir = null)
        {
            Redactor red = Redactor.Build();
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string name = "ClashGuard-diagnostics-" + stamp + ".zip";

            // Collect everything first, then write the zip in one go (no temp folder:
            // some antivirus blocks exes on the Desktop from writing to Temp).
            var entries = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("00-summary.txt", Safe(() => Summary(local, exits, verdict))),
                new KeyValuePair<string, string>("01-firewall.txt", Safe(Firewall)),
                new KeyValuePair<string, string>("02-network.txt", Safe(Network)),
                new KeyValuePair<string, string>("03-clash-verge.txt", Safe(Verge)),
            };
            foreach (KeyValuePair<string, string> f in LogFiles())
                entries.Add(new KeyValuePair<string, string>("logs/" + f.Key, Safe(() => TailLines(f.Value, 400))));

            var targets = new List<string>();
            if (outDir != null) targets.Add(outDir);
            else
            {
                targets.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
                targets.Add(Paths.DataDir);
            }
            Exception last = null;
            foreach (string dir in targets)
            {
                string zip = Path.Combine(dir, name);
                try
                {
                    using (FileStream fs = new FileStream(zip, FileMode.Create, FileAccess.Write))
                    using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
                    {
                        foreach (KeyValuePair<string, string> e in entries)
                        {
                            ZipArchiveEntry entry = archive.CreateEntry(e.Key, CompressionLevel.Optimal);
                            using (var w = new StreamWriter(entry.Open(), Utf8))
                                w.Write(red.Apply(e.Value ?? ""));
                        }
                    }
                    return zip;
                }
                catch (Exception e)
                {
                    last = e;
                    try { if (File.Exists(zip)) File.Delete(zip); } catch { }
                }
            }
            throw last ?? new IOException("no writable folder for the diagnostics zip");
        }

        static string Safe(Func<string> f)
        {
            try { return f(); }
            catch (Exception e) { return "（读取失败：" + e.GetType().Name + " " + e.Message + "）"; }
        }

        static string TailLines(string path, int lines)
        {
            string text = Probe.ReadTail(path, 256 * 1024) ?? "";
            string[] all = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            if (all.Length <= lines) return text;
            return "…（只保留最后 " + lines + " 行）\r\n" + string.Join("\r\n", all.Skip(all.Length - lines));
        }

        /// <summary>published name → source path</summary>
        static IEnumerable<KeyValuePair<string, string>> LogFiles()
        {
            var list = new List<KeyValuePair<string, string>>();
            if (Directory.Exists(Paths.GuardDir))
            {
                foreach (string f in Directory.GetFiles(Paths.GuardDir))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext == ".log" || ext == ".txt")
                        list.Add(new KeyValuePair<string, string>("guard-" + Path.GetFileName(f), f));
                }
            }
            if (Paths.ScriptsDir != null)
            {
                foreach (string n in new[] { "acceptance.log", "disruptive.log" })
                {
                    string f = Path.Combine(Paths.ScriptsDir, n);
                    if (File.Exists(f)) list.Add(new KeyValuePair<string, string>("scripts-" + n, f));
                }
            }
            if (Directory.Exists(Paths.BackupRoot))
            {
                foreach (string d in Directory.GetDirectories(Paths.BackupRoot, "deploy-*").OrderByDescending(x => x).Take(3))
                {
                    string f = Path.Combine(d, "deploy.log");
                    if (File.Exists(f)) list.Add(new KeyValuePair<string, string>(Path.GetFileName(d) + ".log", f));
                }
            }
            string runs = Paths.RunsDir;
            if (Directory.Exists(runs))
            {
                foreach (string f in Directory.GetFiles(runs, "run-*.log").OrderByDescending(x => x).Take(6))
                    list.Add(new KeyValuePair<string, string>(Path.GetFileName(f), f));
            }
            if (File.Exists(App.LogPath)) list.Add(new KeyValuePair<string, string>("tray-app.log", App.LogPath));
            // 过去 24 小时 and before: states and times only
            string history = Path.Combine(Paths.DataDir, "history.log");
            if (File.Exists(history)) list.Add(new KeyValuePair<string, string>("history.log", history));
            if (File.Exists(Updater.LogPath)) list.Add(new KeyValuePair<string, string>("update.log", Updater.LogPath));
            return list;
        }

        // ------------------------------------------------------------ sections

        static string Summary(LocalState l, ExitState x, Verdict v)
        {
            var sb = new StringBuilder();
            sb.AppendLine("ClashGuard 诊断包");
            sb.AppendLine("生成时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
            sb.AppendLine("ClashGuard 版本: " + App.Version);
            sb.AppendLine("系统: " + OsName());
            sb.AppendLine("脚本目录: " + (Paths.ScriptsDir ?? "未找到"));
            sb.AppendLine("程序位置: " + Paths.ExeDir + (Paths.OnDesktop ? "（在桌面上）" : ""));
            sb.AppendLine("数据目录: " + Paths.DataDir + (Paths.DataDirIsFallback ? "（AppData 不可写，疑似被杀软限制）" : ""));
            sb.AppendLine();
            if (v != null)
            {
                sb.AppendLine("== 结论 ==");
                sb.AppendLine(v.State + " / " + v.Headline);
                sb.AppendLine(v.Advice);
                sb.AppendLine();
            }
            if (l != null)
            {
                sb.AppendLine("== 本机状态 (" + l.Time.ToString("HH:mm:ss") + ") ==");
                sb.AppendLine("已部署(off.ps1): " + l.Deployed + "   restore.ps1: " + l.RestoreAvailable + "   off.flag: " + l.OffFlag);
                sb.AppendLine("断网保护: " + (l.KillSwitchOn ? "开着" : "没开") + "   " + l.KillSwitchDetail);
                if (l.PauseUntil.HasValue) sb.AppendLine("暂停到: " + l.PauseUntil.Value.ToString("yyyy-MM-dd HH:mm:ss") + (l.Paused ? "" : "（过滤规则已在，等待自愈任务删除暂停记录）"));
                sb.AppendLine("Clash Verge 版本: " + (l.VergeVersion.Length > 0 ? l.VergeVersion : "未找到") + "   界面语言: " + (L.English ? "English" : "中文") + "（设置: " + L.Choice + "）");
                sb.AppendLine("WFP: " + l.Wfp);
                sb.AppendLine("防火墙: " + l.FirewallDetail + "   全部阻断: " + l.FirewallBlock + "   旧版防火墙方案: " + l.LegacyFirewall);
                sb.AppendLine("ClashGuard 规则数: " + l.GuardRules + "   其他启用的出站放行规则(持久存储): " + l.OtherOutboundAllow +
                              "   读取来源: " + l.FirewallSource + (l.FirewallError != null ? "   错误: " + l.FirewallError : ""));
                sb.AppendLine("TUN(Meta) Up: " + l.TunUp + "   服务已装: " + l.ServiceInstalled + "   服务运行: " + l.ServiceRunning + "   客户端运行: " + l.ClientRunning);
                sb.AppendLine("watchdog 最近: " + (l.WatchdogLast.HasValue ? l.WatchdogLast.Value.ToString("yyyy-MM-dd HH:mm:ss") : "无") + "   " + l.WatchdogLastLine);
                sb.AppendLine("程序文件夹权限: " + FolderAcl.Describe(l.Folder));
                sb.AppendLine("直连程序: " + l.DirectApps.Count + " 个，文件不存在 " + l.MissingDirectApps.Count + " 个");
                sb.AppendLine();
            }
            if (x != null)
            {
                sb.AppendLine("== 出口 (" + x.Time.ToString("HH:mm:ss") + ") ==");
                sb.AppendLine("国内: " + Describe(x.Domestic));
                sb.AppendLine("海外: " + Describe(x.Overseas));
                sb.AppendLine("泄漏判定: " + (Probe.IsLeak(x) ? "是" : "否") + "（海外出口等于国内出口、或海外出口在 CN，即判为泄漏；住宅地址本身会被打码）");
                if (x.Claude != null)
                    sb.AppendLine("Claude (claude.ai/cdn-cgi/trace): " + Describe(x.Claude) + "   泄漏判定: " + (Probe.ClaudeLeak(x) ? "是" : "否"));
                if (x.Type != null)
                    sb.AppendLine("出口类型 (ip-api.com, " + x.Type.Time.ToString("MM-dd HH:mm") + "): " +
                                  (x.Type.Ok ? "hosting=" + x.Type.Hosting + " proxy=" + x.Type.Proxy + " mobile=" + x.Type.Mobile + " " + x.Type.As
                                             : "查不到: " + x.Type.Error));
                if (x.Pure != null)
                    sb.AppendLine("IPPure (my.ippure.com, " + x.Pure.Time.ToString("MM-dd HH:mm") + "): " +
                                  (x.Pure.Ok ? "score=" + x.Pure.Score + " residential=" + x.Pure.Residential + " broadcast=" + x.Pure.Broadcast +
                                               " AS" + x.Pure.Asn + " " + x.Pure.AsOrg + " " + x.Pure.CountryCode +
                                               (x.Pure.Ip != x.Pure.ForIp ? "（看到的 IP 和海外出口不同）" : "")
                                             : "查不到: " + x.Pure.Error));
                if (x.Trust != null)
                    sb.AppendLine("ip.net.coffee (api/iprisk, " + x.Trust.Time.ToString("MM-dd HH:mm") + "): " +
                                  (x.Trust.Ok ? "trust=" + x.Trust.Score + " residential=" + x.Trust.Residential + " datacenter=" + x.Trust.Datacenter +
                                                " flags=" + (x.Trust.Flags.Count > 0 ? string.Join(",", x.Trust.Flags) : "none") +
                                                " AS" + x.Trust.Asn + " " + x.Trust.AsOrg + " " + x.Trust.CountryCode
                                              : "查不到: " + x.Trust.Error));
                if (x.Udp != null)
                {
                    sb.AppendLine("UDP/STUN (" + x.Udp.Time.ToString("HH:mm:ss") + "):");
                    foreach (StunReply r in x.Udp.Domestic.Concat(x.Udp.Overseas))
                        sb.AppendLine("  " + r.Server + "  " + (r.Ok ? r.Mapped : "无回应: " + r.Error));
                    StunReply leak = Probe.UdpLeak(x);
                    sb.AppendLine("UDP 泄漏判定: " + (leak != null ? "是（" + leak.Server + "）" : "否") + "（海外 STUN 看到真实 IP、或看到的不是住宅出口，即判为泄漏）");
                }
                if (x.Dns != null)
                {
                    DnsState d = x.Dns;
                    sb.AppendLine("DNS 泄漏测试 (bash.ws, " + d.Time.ToString("MM-dd HH:mm:ss") + "，测试时断网保护" + (d.Guarded ? "开着" : "没开") +
                                  (d.Guarded != x.Guarded ? "，与现在不同，结果不计" : "") + "): " +
                                  (d.Ok ? "服务器 " + (d.Servers.Count == 0 ? "无" : string.Join("; ", d.Servers.Select(sv => sv.Ip + " " + sv.Country + " " + sv.Org))) +
                                          "   看到的出口 " + d.SeenIp
                                        : "没做成: " + d.Error) +
                                  "   本机 fake-ip: " + (d.FakeIp == null ? "无应答" : d.FakeIp.Value ? "是" : "否") + " (" + d.FakeIpAnswer + ")" +
                                  "   泄漏判定: " + (d.Leak ? "是" : "否") + "（国内的 DNS 服务器参与解析即判为泄漏）");
                }
                sb.AppendLine();
            }
            sb.AppendLine("== 安全软件 ==");
            sb.AppendLine(Safe(SecurityProducts));
            sb.AppendLine();
            sb.AppendLine("== 其他代理 / VPN / 远程控制进程 ==");
            sb.AppendLine(Safe(OtherClients));
            return sb.ToString();
        }

        static string Describe(ExitInfo e)
        {
            if (e == null) return "未检查";
            return e.Ok ? e.Ip + "  " + e.Where : "失败: " + e.Error;
        }

        static string OsName()
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                if (k == null) return Environment.OSVersion.VersionString;
                string product = k.GetValue("ProductName") as string ?? "Windows";
                string display = k.GetValue("DisplayVersion") as string ?? "";
                string build = k.GetValue("CurrentBuild") as string ?? "";
                object ubr = k.GetValue("UBR");
                int b;
                if (int.TryParse(build, out b) && b >= 22000) product = product.Replace("Windows 10", "Windows 11");
                return product + " " + display + " (build " + build + (ubr != null ? "." + ubr : "") + ")";
            }
        }

        static string SecurityProducts()
        {
            var names = new List<string>();
            using (var s = new ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName FROM AntiVirusProduct"))
            {
                foreach (ManagementBaseObject o in s.Get())
                {
                    names.Add(Convert.ToString(o["displayName"]));
                    o.Dispose();
                }
            }
            return names.Count == 0 ? "（没有登记的杀软）" : string.Join("\r\n", names.Distinct());
        }

        static readonly string[] ClientTokens =
        {
            "v2ray", "xray", "sing-box", "clash", "mihomo", "nekoray", "nekobox", "hiddify", "shadowsocks", "trojan",
            "netch", "proxifier", "tailscale", "wireguard", "openvpn", "zerotier", "todesk", "sunlogin", "anydesk",
            "teamviewer", "adspower", "360tray", "zhudongfangyu", "hipstray", "usysdiag",
        };

        static string OtherClients()
        {
            var hits = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    string n = p.ProcessName.ToLowerInvariant();
                    if (ClientTokens.Any(t => n.Contains(t))) hits.Add(p.ProcessName);
                }
                catch { }
                finally { p.Dispose(); }
            }
            return hits.Count == 0 ? "（无）" : string.Join("\r\n", hits);
        }

        static object GetProp(Type t, object o, string name, params object[] args)
        {
            return t.InvokeMember(name, BindingFlags.GetProperty, null, o, args);
        }

        static string Firewall()
        {
            try { return FirewallCom(); }
            catch (Exception e)
            {
                Exception inner = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                return "（防火墙接口读取失败：" + inner.GetType().Name + " " + inner.Message +
                       "。常见原因是杀软拦截，以下改从注册表读取本地策略）\r\n\r\n" + FirewallFromRegistry();
            }
        }

        static string FirewallFromRegistry()
        {
            var sb = new StringBuilder();
            sb.AppendLine("== 防火墙配置文件（注册表） ==");
            foreach (FirewallRegistry.Profile p in FirewallRegistry.Profiles())
                sb.AppendLine(p.Name + ": Enabled=" + p.Enabled + " Inbound=" + (p.InboundBlock ? "Block" : "Allow") +
                              " Outbound=" + (p.OutboundBlock ? "Block" : "Allow"));
            sb.AppendLine();
            List<FirewallRegistry.Rule> rules = FirewallRegistry.Rules();
            List<FirewallRegistry.Rule> guard = rules.Where(r => r.Group == "ClashGuard" || r.Group == "ClashGuardRepair").ToList();
            List<FirewallRegistry.Rule> other = rules.Where(r => r.Group != "ClashGuard" && r.Group != "ClashGuardRepair" && r.Outbound && r.Allow && r.Active).ToList();
            sb.AppendLine("== ClashGuard 规则 (" + guard.Count + ") ==");
            foreach (FirewallRegistry.Rule r in guard.OrderBy(r => r.Name)) sb.AppendLine(r.Raw);
            sb.AppendLine();
            sb.AppendLine("== 其他启用的出站放行规则 (" + other.Count + ")，保护开启时应为 0 ==");
            foreach (FirewallRegistry.Rule r in other.OrderBy(r => r.Name).Take(80)) sb.AppendLine(r.Name + " | app=" + (r.App == "" ? "-" : r.App));
            if (other.Count > 80) sb.AppendLine("…");
            return sb.ToString();
        }

        static string FirewallCom()
        {
            var sb = new StringBuilder();
            Type t = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            object pol = Activator.CreateInstance(t);
            try
            {
                sb.AppendLine("== 防火墙配置文件 ==");
                int[] ids = { 1, 2, 4 };
                string[] names = { "Domain", "Private", "Public" };
                for (int i = 0; i < 3; i++)
                {
                    sb.AppendLine(names[i] + ": Enabled=" + GetProp(t, pol, "FirewallEnabled", ids[i]) +
                                  " Inbound=" + Act(GetProp(t, pol, "DefaultInboundAction", ids[i])) +
                                  " Outbound=" + Act(GetProp(t, pol, "DefaultOutboundAction", ids[i])));
                }
                sb.AppendLine();
                var guard = new List<string>();
                var other = new List<string>();
                object rules = GetProp(t, pol, "Rules");
                try
                {
                    Probe.EachRule(rules, o =>
                    {
                        dynamic r = o;
                        string g = r.Grouping as string;
                        if (g == "ClashGuard" || g == "ClashGuardRepair")
                        {
                            guard.Add(string.Format("{0} | enabled={1} dir={2} action={3} app={4} remote={5} proto={6}",
                                r.Name, r.Enabled, (int)r.Direction == 2 ? "out" : "in", Act(r.Action),
                                r.ApplicationName ?? "-", r.RemoteAddresses ?? "-", r.Protocol));
                        }
                        else if ((int)r.Direction == 2 && (int)r.Action == 1 && (bool)r.Enabled)
                        {
                            other.Add((string)r.Name + " | app=" + (r.ApplicationName ?? "-"));
                        }
                    });
                }
                finally { Marshal.ReleaseComObject(rules); }
                sb.AppendLine("== ClashGuard 规则 (" + guard.Count + ") ==");
                foreach (string s in guard.OrderBy(x => x)) sb.AppendLine(s);
                sb.AppendLine();
                sb.AppendLine("== 其他启用的出站放行规则 (" + other.Count + ")，保护开启时应为 0 ==");
                foreach (string s in other.OrderBy(x => x).Take(80)) sb.AppendLine(s);
                if (other.Count > 80) sb.AppendLine("…");
            }
            finally
            {
                Marshal.ReleaseComObject(pol);
            }
            return sb.ToString();
        }

        static string Act(object a)
        {
            int v = Convert.ToInt32(a);
            return v == 0 ? "Block" : v == 1 ? "Allow" : v.ToString();
        }

        static string Network()
        {
            var sb = new StringBuilder();
            sb.AppendLine("== 网卡 ==");
            foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var addrs = new List<string>();
                try
                {
                    foreach (UnicastIPAddressInformation a in n.GetIPProperties().UnicastAddresses)
                        if (a.Address.AddressFamily == AddressFamily.InterNetwork) addrs.Add(a.Address.ToString());
                }
                catch { }
                sb.AppendLine(n.Name + " | " + n.Description + " | " + n.NetworkInterfaceType + " | " + n.OperationalStatus +
                              " | " + string.Join(",", addrs));
            }
            sb.AppendLine();
            sb.AppendLine("== 系统代理 (HKCU) ==");
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
            {
                if (k != null)
                {
                    sb.AppendLine("ProxyEnable=" + k.GetValue("ProxyEnable") + " ProxyServer=" + k.GetValue("ProxyServer") +
                                  " AutoConfigURL=" + k.GetValue("AutoConfigURL"));
                }
            }
            sb.AppendLine();
            sb.AppendLine("== Chrome WebRTC 策略 ==");
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Google\Chrome"))
            {
                sb.AppendLine("WebRtcIPHandling=" + (k == null ? "(无)" : Convert.ToString(k.GetValue("WebRtcIPHandling") ?? "(无)")));
            }
            sb.AppendLine();
            sb.AppendLine("== 默认路由 (route print -4 0.0.0.0) ==");
            sb.AppendLine(RunCapture("route.exe", "print -4 0.0.0.0"));
            return sb.ToString();
        }

        static string RunCapture(string exe, string args)
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            };
            using (Process p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                p.WaitForExit(5000);
                return o;
            }
        }

        static readonly Regex VergeKeys = new Regex(@"^(enable_\w+|clash_core|verge_\w*port\w*|tun_\w+|auto_close_connection|proxy_auto_config)\s*:.*$", RegexOptions.Multiline);
        static readonly Regex ConfigKeys = new Regex(@"^\s*(mode|ipv6|mixed-port|allow-lan|log-level|stack|strict-route|auto-route|auto-detect-interface|enhanced-mode|fake-ip-range|dns-hijack|enable|device)\s*:.*$", RegexOptions.Multiline);

        static string Verge()
        {
            var sb = new StringBuilder();
            string exe = Paths.FindClashVergeExe();
            sb.AppendLine("clash-verge.exe: " + (exe ?? "未找到"));
            if (exe != null)
            {
                FileVersionInfo fv = FileVersionInfo.GetVersionInfo(exe);
                sb.AppendLine("版本: " + fv.FileMajorPart + "." + fv.FileMinorPart + "." + fv.FileBuildPart);
            }
            sb.AppendLine();
            string dir = Paths.VergeDataDir;
            sb.AppendLine("== verge.yaml（只取开关项） ==");
            sb.AppendLine(Pick(Path.Combine(dir, "verge.yaml"), VergeKeys));
            sb.AppendLine("== config.yaml（只取模式/TUN/DNS 项，不含 secret） ==");
            sb.AppendLine(Pick(Path.Combine(dir, "config.yaml"), ConfigKeys));
            sb.AppendLine("== clash-verge.yaml（内核实际运行的配置，只取模式/TUN/DNS 项） ==");
            sb.AppendLine(Pick(Path.Combine(dir, "clash-verge.yaml"), ConfigKeys));
            sb.AppendLine("== 当前配置 ==");
            try
            {
                string perr;
                string cur = ProfileEditor.CurrentProfilePath(out perr);
                sb.AppendLine("profiles.yaml: " + (cur != null ? "当前配置 " + Path.GetFileName(cur) : perr));
            }
            catch (Exception e) { sb.AppendLine("profiles.yaml: 读取失败 " + e.Message); }
            sb.AppendLine("内核运行的配置含 Overseas 组（Clash Verge 已加载 ClashGuard 的配置）: " + (CoreCheck.ProfileLoaded() ? "是" : "否"));
            sb.AppendLine("== 规则集 ==");
            string rd = Path.Combine(dir, "ruleset");
            if (!Directory.Exists(rd)) sb.AppendLine("ruleset 目录不存在");
            else
                foreach (string f in Directory.GetFiles(rd))
                {
                    var fi = new FileInfo(f);
                    sb.AppendLine(fi.Name + "  " + fi.Length + " B  " + fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
                }
            List<Verge.RuleProvider> providers = null;
            try { providers = ClashGuard.Verge.RuleProviders(); } catch { }
            if (providers == null) sb.AppendLine("内核 API: 连不上");
            else
                foreach (Verge.RuleProvider r in providers)
                    sb.AppendLine("内核 API: " + r.Name + " " + r.Vehicle + " 规则 " + r.Rules + " 条，更新于 " + r.UpdatedAt);
            sb.AppendLine();
            sb.AppendLine("== profiles 目录（只列文件名，不含内容） ==");
            string pd = Path.Combine(dir, "profiles");
            if (Directory.Exists(pd))
                foreach (string f in Directory.GetFiles(pd)) sb.AppendLine(Path.GetFileName(f) + "  " + new FileInfo(f).Length + " B");
            return sb.ToString();
        }

        static string Pick(string path, Regex keys)
        {
            if (!File.Exists(path)) return "（文件不存在）";
            string text = File.ReadAllText(path, Encoding.UTF8);
            var sb = new StringBuilder();
            foreach (Match m in keys.Matches(text)) sb.AppendLine(m.Value.TrimEnd('\r'));
            return sb.ToString();
        }
    }

    /// <summary>Scrubs secrets from text before it leaves the machine.</summary>
    sealed class Redactor
    {
        readonly List<string> _literals = new List<string>();
        readonly string _user = Environment.UserName;
        readonly string _machine = Environment.MachineName;

        static readonly Regex SecretKeys = new Regex(
            @"(?i)\b(server|password|passwd|username|uuid|public-key|private-key|short-id|sni|servername|auth|auth-str|obfs-password|token|psk|secret)\s*:\s*(""([^""]*)""|'([^']*)'|([^\s,}#]+))");

        public static Redactor Build()
        {
            var r = new Redactor();
            var files = new List<string>();
            string pd = Path.Combine(Paths.VergeDataDir, "profiles");
            if (Directory.Exists(pd)) files.AddRange(Directory.GetFiles(pd, "*.yaml"));
            files.Add(Path.Combine(Path.GetTempPath(), "guard.yaml"));
            files.Add(Path.Combine(Paths.VergeDataDir, "config.yaml"));
            var seen = new HashSet<string>();
            long budget = 8 * 1024 * 1024;
            foreach (string f in files)
            {
                try
                {
                    if (!File.Exists(f)) continue;
                    long len = new FileInfo(f).Length;
                    if (len > budget) continue;
                    budget -= len;
                    foreach (Match m in SecretKeys.Matches(File.ReadAllText(f, Encoding.UTF8)))
                    {
                        string v = m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Success ? m.Groups[4].Value : m.Groups[5].Value;
                        v = v.Trim();
                        if (v.Length >= 4 && !IsBoring(v) && seen.Add(v)) r._literals.Add(v);
                    }
                }
                catch { }
            }
            // Other people's accounts that can change the program folder (named in the advice).
            try
            {
                FolderAcl.Result folder = FolderAcl.Cached();
                if (folder != null)
                    foreach (string n in folder.Personal)
                        if (n.Length >= 3 && seen.Add(n)) r._literals.Add(n);
            }
            catch { }
            r._literals.Sort((a, b) => b.Length.CompareTo(a.Length));
            return r;
        }

        static bool IsBoring(string v)
        {
            string l = v.ToLowerInvariant();
            return l == "true" || l == "false" || l == "null" || l == "none" || l == "auto" ||
                   Regex.IsMatch(v, @"^(127\.|0\.0\.0\.0|localhost|198\.18\.|::1)");
        }

        public string Apply(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            foreach (string lit in _literals) text = text.Replace(lit, "<redacted>");

            // scheme://user:pass@host
            text = Regex.Replace(text, @"\b([a-zA-Z][a-zA-Z0-9+.\-]*://)[^\s/@]+@", "$1<redacted>@");
            // key: value secrets in any text
            text = Regex.Replace(text,
                @"(?i)\b(password|passwd|username|uuid|public-key|private-key|short-id|auth-str|obfs-password|token|psk|secret)(\s*[:=]\s*)(""[^""]*""|'[^']*'|[^\s,}]+)",
                "$1$2<redacted>");
            // host:port:user:pass (the residential format in the README)
            text = Regex.Replace(text, @"\b([A-Za-z0-9.\-]+\.[A-Za-z]{2,}|\d{1,3}(?:\.\d{1,3}){3}):(\d{2,5}):[^\s:]+:[^\s:]+",
                "$1:$2:<redacted>");
            // Public IPv4 → first two octets.
            text = Regex.Replace(text, @"(?<![\d.])(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?![\d.])", MaskIp);
            // User and machine names (paths, logs).
            text = Regex.Replace(text, @"(?i)\\Users\\[^\\\s""']+", @"\Users\<user>");
            if (_user.Length >= 3) text = Regex.Replace(text, @"(?i)(?<![\w])" + Regex.Escape(_user) + @"(?![\w])", "<user>");
            if (_machine.Length >= 3) text = Regex.Replace(text, @"(?i)(?<![\w])" + Regex.Escape(_machine) + @"(?![\w])", "<pc>");
            return text;
        }

        /// <summary>
        /// For screenshots of the main window: public IPv4 keeps its first two octets, IPv6 its
        /// first two groups. Times (12:34:56) are not addresses: IPv6 needs "::" or 3+ colons.
        /// </summary>
        public static string MaskIps(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            text = Regex.Replace(text, @"(?<![\d.])(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?![\d.])", MaskIp);
            return Regex.Replace(text, @"(?<![0-9A-Fa-f:])[0-9A-Fa-f]{1,4}(?::[0-9A-Fa-f]{0,4}){2,7}(?![0-9A-Fa-f:])", m =>
            {
                string v = m.Value;
                if (!v.Contains("::") && v.Split(':').Length < 4) return v;
                string[] g = v.Split(':');
                return g[0] + ":" + g[1] + ":*";
            });
        }

        static readonly HashSet<string> KeepIps = new HashSet<string>
        {
            "1.1.1.1", "1.0.0.1", "8.8.8.8", "8.8.4.4", "9.9.9.9", "223.5.5.5", "223.6.6.6", "119.29.29.29",
            "114.114.114.114", "180.76.76.76", "0.0.0.0", "255.255.255.255",
        };

        static string MaskIp(Match m)
        {
            int a, b, c, d;
            if (!int.TryParse(m.Groups[1].Value, out a) || !int.TryParse(m.Groups[2].Value, out b) ||
                !int.TryParse(m.Groups[3].Value, out c) || !int.TryParse(m.Groups[4].Value, out d) ||
                a > 255 || b > 255 || c > 255 || d > 255)
                return m.Value;
            if (KeepIps.Contains(m.Value)) return m.Value;
            bool priv = a == 10 || a == 127 || a == 0 || a >= 224 ||
                        (a == 172 && b >= 16 && b <= 31) || (a == 192 && b == 168) || (a == 169 && b == 254) ||
                        (a == 100 && b >= 64 && b <= 127) || (a == 198 && (b == 18 || b == 19));
            return priv ? m.Value : a + "." + b + ".*.*";
        }
    }
}
