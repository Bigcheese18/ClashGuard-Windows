using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace WfpProto
{
    sealed class Options
    {
        public TunMatch Tun = TunMatch.Address;
        public int Minutes = 30;
        public string Out;
        public string TunName;
        public bool NoPause;
        public int Rounds = 2;

        public static Options Parse(string[] a, int start)
        {
            var o = new Options();
            for (int i = start; i < a.Length; i++)
            {
                string k = a[i].ToLowerInvariant();
                Func<string> next = () =>
                {
                    if (i + 1 >= a.Length) throw new ArgumentException(k + " 后面要跟一个值");
                    return a[++i];
                };
                switch (k)
                {
                    case "--tun":
                        string v = next().ToLowerInvariant();
                        if (v == "address") o.Tun = TunMatch.Address;
                        else if (v == "luid") o.Tun = TunMatch.Luid;
                        else throw new ArgumentException("--tun 只能是 address 或 luid");
                        break;
                    case "--minutes":
                        int m;
                        if (!int.TryParse(next(), out m) || m < 1 || m > 120) throw new ArgumentException("--minutes 要在 1 到 120 之间");
                        o.Minutes = m;
                        break;
                    case "--out": o.Out = next(); break;
                    case "--tun-name": o.TunName = next(); break;
                    case "--no-pause": o.NoPause = true; break;
                    case "--rounds":
                        int n;
                        if (!int.TryParse(next(), out n) || n < 0 || n > 2) throw new ArgumentException("--rounds 要在 0 到 2 之间");
                        o.Rounds = n;
                        break;
                    default: throw new ArgumentException("不认识的参数：" + a[i]);
                }
            }
            return o;
        }
    }

    /// <summary>Console output, copied into the report (and into --out when given).</summary>
    static class Log
    {
        static readonly StringBuilder Report = new StringBuilder();
        static StreamWriter _file;
        static readonly object Lock = new object();

        public static void OpenFile(string path)
        {
            _file = new StreamWriter(path, false, new UTF8Encoding(true)) { AutoFlush = true };
        }

        public static void Close()
        {
            lock (Lock)
            {
                if (_file != null) { _file.Dispose(); _file = null; }
            }
        }

        public static void Line(string s = "")
        {
            lock (Lock)
            {
                Console.WriteLine(s);
                Report.AppendLine(s);
                if (_file != null) _file.WriteLine(s);
            }
        }

        public static void Color(ConsoleColor c, string s)
        {
            lock (Lock)
            {
                ConsoleColor old = Console.ForegroundColor;
                Console.ForegroundColor = c;
                Line(s);
                Console.ForegroundColor = old;
            }
        }

        public static string Text { get { lock (Lock) return Report.ToString(); } }
    }

    sealed class Env
    {
        public Adapter Tun, Phys;
        public IPAddress Gateway, DnsServer;
        public List<string> CorePaths = new List<string>();
        public bool CoreRunning;
        public string VergeExe, VergeVersion;
        public string Self;

        public static Env Detect(string tunName)
        {
            var e = new Env { Self = Process.GetCurrentProcess().MainModule.FileName };
            e.Tun = Net.FindTun(tunName);
            e.Phys = Net.FindPhysical(e.Tun);
            if (e.Phys != null)
            {
                e.Gateway = e.Phys.V4Gateways.FirstOrDefault();
                e.DnsServer = e.Phys.V4Dns.FirstOrDefault(Net.IsLan) ?? e.Gateway;
            }
            e.FindCore();
            return e;
        }

        /// <summary>The same programs ClashGuard's firewall rules let through, plus whatever core is running now.</summary>
        void FindCore()
        {
            Action<string> add = p =>
            {
                if (!string.IsNullOrEmpty(p) && File.Exists(p) && !CorePaths.Contains(p, StringComparer.OrdinalIgnoreCase)) CorePaths.Add(p);
            };
            foreach (string n in new[] { "verge-mihomo", "verge-mihomo-alpha", "clash-verge-service", "clash-verge" })
            {
                foreach (Process p in Process.GetProcessesByName(n))
                {
                    using (p)
                    {
                        string path = Native.ProcessPath(p.Id);
                        if (n.StartsWith("verge-mihomo")) CoreRunning = true;
                        if (n == "clash-verge" && path != null) VergeExe = path;
                        add(path);
                    }
                }
            }
            string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            add(Path.Combine(data, @"clash-verge-service\cores\verge-mihomo.exe"));
            add(Path.Combine(data, @"clash-verge-service\cores\verge-mihomo-alpha.exe"));
            add(Path.Combine(data, @"clash-verge-service\bin\clash-verge-service.exe"));
            var dirs = new List<string>
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Clash Verge"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Clash Verge"),
                @"D:\Clash Verge",
            };
            if (VergeExe != null) dirs.Insert(0, Path.GetDirectoryName(VergeExe));
            foreach (string d in dirs)
            {
                add(Path.Combine(d, "verge-mihomo.exe"));
                add(Path.Combine(d, "verge-mihomo-alpha.exe"));
                add(Path.Combine(d, @"resources\clash-verge-service.exe"));
                add(Path.Combine(d, "clash-verge.exe"));
                if (VergeExe == null && File.Exists(Path.Combine(d, "clash-verge.exe"))) VergeExe = Path.Combine(d, "clash-verge.exe");
            }
            if (VergeExe != null)
            {
                try { VergeVersion = FileVersionInfo.GetVersionInfo(VergeExe).ProductVersion; } catch (Exception) { }
            }
        }

        /// <summary>Edition, release and build from the registry (Environment.OSVersion stops at 6.2 without a manifest).</summary>
        static string WindowsVersion()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    string build = Convert.ToString(k.GetValue("CurrentBuild"));
                    int b;
                    string name = int.TryParse(build, out b) && b >= 22000 ? "Windows 11" : "Windows 10";
                    return name + " " + k.GetValue("EditionID") + " " + k.GetValue("DisplayVersion") + "（内部版本 " + build + "." + k.GetValue("UBR") + "）";
                }
            }
            catch (Exception) { return Environment.OSVersion.VersionString; }
        }

        public void Print()
        {
            Log.Line("系统：" + WindowsVersion());
            Log.Line("Clash Verge：" + (VergeExe != null ? VergeExe + (VergeVersion != null ? "（版本 " + VergeVersion + "）" : "") : "没找到"));
            Log.Line("Clash 内核：" + (CoreRunning ? "在运行" : "没在运行"));
            Log.Line("会放行的程序（和 ClashGuard 现在的防火墙规则同一份名单）：");
            if (CorePaths.Count == 0) Log.Line("  （一个也没找到）");
            foreach (string p in CorePaths) Log.Line("  " + p);
            Log.Line("TUN 网卡：" + (Tun != null ? Tun.Name + "（" + Tun.Description + "，" + (Tun.Up ? "已连接" : "未连接") + "）" : "没找到"));
            if (Tun != null) Log.Line("  " + Tun.Identity);
            Log.Line("物理网卡：" + (Phys != null ? Phys.Name + "（" + Phys.Description + "）地址 " + Phys.V4 : "没找到"));
            Log.Line("网关：" + (Gateway != null ? Gateway.ToString() : "无") + "    路由器 DNS：" + (DnsServer != null ? DnsServer.ToString() : "无"));
            Log.Line("Windows 防火墙：" + WinFirewall.Describe());
        }
    }

    sealed class Result
    {
        public int Group;
        public string Name;
        public bool Pass;
    }

    static class Program
    {
        const string Version = "0.1.1";

        static readonly string[] GroupNames =
        {
            "其他",
            "问题 1：保护有效（不经 TUN 的连接都被拦住）",
            "问题 2：Clash 正常（经 TUN 的国内、海外和局域网都通）",
            "问题 3：TUN 关掉再打开以后仍然放行",
            "问题 4：Windows 防火墙的放行规则、关掉 Windows 防火墙，都绕不过去",
        };

        static readonly List<Result> Results = new List<Result>();
        static readonly object CleanupLock = new object();
        static WfpSession _session;
        static Dictionary<int, bool> _wfSaved;
        static bool _wfRuleAdded;
        static Timer _timeout;
        static readonly string[] LeakTargets = { "223.5.5.5", "223.6.6.6", "119.29.29.29" };
        static IPAddress _leakTarget;
        static Native.ConsoleCtrlHandler _ctrlHandler;  // kept referenced while registered

        static int Main(string[] args)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch (IOException) { }
            string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "test";
            Options o;
            try { o = Options.Parse(args, args.Length > 0 ? 1 : 0); }
            catch (ArgumentException e)
            {
                Console.WriteLine(e.Message);
                Usage();
                return 2;
            }

            bool admin = cmd == "check" || cmd == "on" || cmd == "test";
            if (admin && !IsAdmin()) return Elevate(args.Length > 0 ? args : new[] { "test" }, o);

            if (o.Out != null) Log.OpenFile(o.Out);
            try
            {
                switch (cmd)
                {
                    case "info": return Info(o);
                    case "list": return ListCommand();
                    case "check": return SelfCheck(o);
                    case "on": return On(o);
                    case "test": return Test(o);
                    default: Usage(); return 2;
                }
            }
            catch (Exception e)
            {
                Log.Color(ConsoleColor.Red, "出错了：" + e.Message);
                Log.Line(e.ToString());
                Cleanup();
                Pause(o);
                return 1;
            }
            finally
            {
                Cleanup();
                Log.Close();
            }
        }

        static void Usage()
        {
            Console.WriteLine("wfp-proto " + Version + "  ClashGuard 断网保护的 WFP 原型");
            Console.WriteLine("  (不带参数) / test   在虚拟机里一步步测试，结果写到桌面（要管理员）");
            Console.WriteLine("  info                看看找到的网卡、内核和防火墙状态（不改任何东西）");
            Console.WriteLine("  check               自检：规则只对本程序自己生效，不影响别的程序（要管理员）");
            Console.WriteLine("  on                  打开规则，按回车关闭，自己随便试（要管理员）");
            Console.WriteLine("  list                看系统里有没有原型的规则");
            Console.WriteLine("选项：--tun address|luid  按地址还是按 LUID 认 TUN（默认 address）");
            Console.WriteLine("      --minutes N  最多开着规则 N 分钟（默认 30）   --tun-name 名字  指定 TUN 网卡名");
            Console.WriteLine("      --out 文件  输出也写进这个文件   --no-pause  结束时不等回车");
            Console.WriteLine("      --rounds N  TUN 关掉再打开测几轮（0-2，默认 2；0 就是跳过问题 3）");
        }

        // ---------------------------------------------------------------- the VM test

        static int Test(Options o)
        {
            Native.CheckLayout();
            InstallCleanupHandlers();
            Log.Color(ConsoleColor.White, "ClashGuard 断网保护 WFP 原型测试 " + Version + "    " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            Log.Line("规则放在 WFP 的临时会话里：这个窗口一关、程序一退出，规则就自动删除，网络回到原样。");
            Log.Line("最多开 " + o.Minutes + " 分钟，到时间自动关闭。随时可以按 Ctrl+C 结束。");
            Log.Line("TUN 的认法：" + (o.Tun == TunMatch.Address ? "按地址" : "按 LUID"));
            Log.Line();

            Env env = Env.Detect(o.TunName);
            env.Print();

            if (env.Tun == null || !env.Tun.Up || env.Tun.V4 == null)
                return Stop(o, "没找到连着的 TUN 网卡。请先在 Clash Verge 里打开「虚拟网卡模式」，确认能上网，再运行这个测试。");
            if (env.Phys == null)
                return Stop(o, "没找到有网关的物理网卡，测不了「绕过 TUN」。");
            if (env.CorePaths.Count == 0 || !env.CoreRunning)
                return Stop(o, "没找到正在运行的 Clash 内核（verge-mihomo）。请先打开 Clash Verge。");
            if (WinFirewall.CurrentBlocksOutbound())
                return Stop(o, "这台电脑的 Windows 防火墙出站默认是「阻止」，应该是部署过 ClashGuard 的断网保护。" +
                               "请先关掉它（管理员运行 C:\\Program Files\\ClashGuard\\off.ps1），不然分不清是谁拦的。");
            Adapter tun0 = env.Tun;

            Section("第 0 步：还没开规则，先看现在的样子");
            Probe a = Retry(Net.Overseas, 2, 2000);
            Log.Line("  经 TUN 访问海外（1.1.1.1）：" + a.Text);
            if (a.Outcome != Outcome.Ok)
                return Stop(o, "经 TUN 访问海外不通：Clash 本身还没配好。先在 Clash Verge 里确认能上网，再运行这个测试。");
            // A domestic address: overseas ones such as 1.1.1.1 often time out when dialled directly from
            // China, which would hide the difference. Any non-LAN address shows the bypass equally well.
            Probe b = null;
            foreach (string target in LeakTargets)
            {
                _leakTarget = IPAddress.Parse(target);
                b = Net.Tcp(_leakTarget, 443, env.Phys.V4, 6000);
                if (b.Outcome == Outcome.Ok) break;
            }
            bool leakPath = b.Outcome == Outcome.Ok;
            Log.Line("  绑物理网卡直连外网（绕过 TUN，连 " + _leakTarget + ":443）：" + b.Text);
            if (leakPath) Log.Line("    这就是没有断网保护时绕过代理、用真实 IP 出去的路（WebRTC 就能这样走）。开了规则以后它应该被拦。");
            else Log.Color(ConsoleColor.Yellow, "    现在就连不上，所以后面这一项「被拦」证明不了什么，结论会注明。");
            Log.Line("  国内网站（myip.ipip.net）：" + Net.Domestic().Text);

            Section("第 1 步：打开 WFP 规则");
            _session = WfpSession.OpenDynamic();
            var plan = new Plan { Tun = o.Tun, TunV4 = env.Tun.V4, TunLuid = env.Tun.Luid, CorePaths = env.CorePaths };
            List<Rule> rules = RuleSet.Build(plan, _session);
            _session.Add(rules);
            PrintRules(rules);
            StartTimeout(o.Minutes);

            Section("问题 1、2：TUN 开着的时候");
            Expect(2, "经 TUN 访问海外", Retry(Net.Overseas, 3, 2000), Outcome.Ok);
            Expect(2, "国内网站", Retry(Net.Domestic, 3, 2000), Outcome.Ok);
            if (leakPath) Expect(1, "绑物理网卡直连外网（绕过 TUN）", PhysProbe(env), Outcome.Blocked);
            else Log.Line("  （跳过「绑物理网卡直连」：没开规则时它就不通）");
            if (env.Gateway != null)
                ExpectNot(2, "局域网（网关 " + env.Gateway + " 的 80 端口；拒绝或超时都算没被拦）", Net.Tcp(env.Gateway, 80, null, 3000), Outcome.Blocked);
            if (env.DnsServer != null)
                Expect(1, "直接连路由器的 DNS（" + env.DnsServer + ":53）", Net.Tcp(env.DnsServer, 53, null, 3000), Outcome.Blocked);

            Section("问题 4：Windows 防火墙能不能放行绕过去");
            if (leakPath)
            {
                WinFirewall.AddAllowRule(env.Self);
                _wfRuleAdded = true;
                Log.Line("  已在 Windows 防火墙里加了一条「放行本程序出站」的规则。");
                Expect(4, "有这条放行规则时，绑物理网卡直连外网", PhysProbe(env), Outcome.Blocked);
                WinFirewall.RemoveRule();
                _wfRuleAdded = false;
                Log.Line("  已删掉这条规则。");

                _wfSaved = WinFirewall.Snapshot();
                WinFirewall.SetAll(false);
                Log.Line("  已临时关掉 Windows 防火墙（三个配置文件）。");
                Expect(4, "关掉 Windows 防火墙后，绑物理网卡直连外网", PhysProbe(env), Outcome.Blocked);
                Expect(2, "关掉 Windows 防火墙后，经 TUN 访问海外", Retry(Net.Overseas, 2, 2000), Outcome.Ok);
                WinFirewall.Restore(_wfSaved);
                _wfSaved = null;
                Log.Line("  Windows 防火墙已恢复：" + WinFirewall.Describe());
            }
            else Log.Line("  （跳过：没开规则时绑物理网卡直连就不通，测不出区别）");

            var changes = new List<string>();
            bool luidSame = true, addrSame = true, guidSame = true;
            for (int round = 1; round <= o.Rounds; round++)
            {
                Section("问题 3：TUN 关掉再打开（第 " + round + " 轮，共 " + o.Rounds + " 轮）");
                Ask("请到 Clash Verge 的「设置」里关掉「虚拟网卡模式」，关掉后回到这里按回车。");
                WaitTun(o.TunName, false);
                Expect(1, "TUN 关着：直连海外 1.1.1.1", Net.Tcp(IPAddress.Parse("1.1.1.1"), 443, null, 6000), Outcome.Blocked);
                ExpectNot(1, "TUN 关着：国内网站", Net.Domestic(), Outcome.Ok);
                if (env.DnsServer != null)
                    Expect(1, "TUN 关着：直接连路由器的 DNS（" + env.DnsServer + ":53）", Net.Tcp(env.DnsServer, 53, null, 3000), Outcome.Blocked);

                Ask("请再打开「虚拟网卡模式」，打开后按回车（程序会等 TUN 网卡出现，最多 90 秒）。");
                Adapter t = WaitTun(o.TunName, true);
                FlushDns();
                Log.Line("  重建前：" + tun0.Identity);
                Log.Line("  重建后：" + t.Identity);
                if (t.Id != tun0.Id) { guidSame = false; changes.Add("第 " + round + " 轮 GUID 变了"); }
                if (t.Luid != tun0.Luid) { luidSame = false; changes.Add("第 " + round + " 轮 LUID 变了"); }
                if (!Equals(t.V4, tun0.V4)) { addrSame = false; changes.Add("第 " + round + " 轮地址变了"); }
                Log.Line("  GUID " + (t.Id == tun0.Id ? "没变" : "变了") + "，LUID " + (t.Luid == tun0.Luid ? "没变" : "变了") +
                         "，地址 " + (Equals(t.V4, tun0.V4) ? "没变" : "变了"));

                Expect(3, "第 " + round + " 轮打开后：经 TUN 访问海外", Retry(Net.Overseas, 5, 3000), Outcome.Ok);
                Expect(3, "第 " + round + " 轮打开后：国内网站", Retry(Net.Domestic, 3, 3000), Outcome.Ok);
                if (leakPath) Expect(1, "第 " + round + " 轮打开后：绑物理网卡直连外网", PhysProbe(env), Outcome.Blocked);
            }

            Section("其他：普通权限（不是管理员）能不能读到规则状态");
            string userList = ListAsUser(env.Self);
            Log.Line("  " + userList);

            if (o.Rounds > 0)
            {
                Section("可选：自己用浏览器试试");
                Ask("规则还开着。可以用浏览器打开几个国内、海外网站（比如 baidu.com、google.com）看看是不是都正常。看完按回车，程序会关闭规则。");
            }

            Section("最后：关闭规则");
            StopTimeout();
            _session.Dispose();
            _session = null;
            Log.Line("  WFP 临时会话已关闭。");
            WfpSession.ListResult after = WfpSession.List();
            Record(0, "关闭后系统里不再有原型的规则", after.OpenError == 0 && after.EnumError == 0 && after.Ours == 0,
                   after.OpenError != 0 || after.EnumError != 0 ? "读不到（" + Native.Hex(after.OpenError | after.EnumError) + "）" : "还剩 " + after.Ours + " 条", "0 条");
            if (leakPath) Expect(0, "关闭后：绑物理网卡直连恢复能通", PhysProbe(env), Outcome.Ok);
            Expect(0, "关闭后：经 TUN 访问海外", Retry(Net.Overseas, 2, 2000), Outcome.Ok);

            Summary(o, leakPath, luidSame, addrSame, guidSame, changes, userList);
            string report = WriteReport();
            Log.Line();
            Log.Color(ConsoleColor.White, "结果已保存到：" + report);
            Log.Line("把这个文件发给我就行（里面的公网 IP 只留了前两段）。");
            Pause(o);
            return Results.All(r => r.Pass) ? 0 : 1;
        }

        static Probe PhysProbe(Env env)
        {
            return Net.Tcp(_leakTarget, 443, env.Phys.V4, 6000);
        }

        static void Summary(Options o, bool leakPath, bool luidSame, bool addrSame, bool guidSame, List<string> changes, string userList)
        {
            Section("结论");
            for (int g = 1; g <= 4; g++) GroupLine(g);
            GroupLine(0);
            if (!leakPath)
                Log.Color(ConsoleColor.Yellow, "  注意：没开规则时「绑物理网卡直连」就不通，问题 1 和 4 里跟它有关的项没测。");

            Log.Line();
            if (o.Rounds == 0)
            {
                Log.Line("  这次没测 TUN 重建（--rounds 0）。");
                Log.Line("  普通权限读规则状态：" + userList);
                return;
            }
            bool q3 = Results.Where(r => r.Group == 3).All(r => r.Pass);
            string used = o.Tun == TunMatch.Address ? "按地址" : "按 LUID";
            Log.Line("  TUN 的认法（这是原型要回答的关键问题）：");
            Log.Line("    " + used + "认（这次用的）：" + (q3 ? "可行，两轮重建后都正常放行" : "不行，重建以后不放行了"));
            if (o.Tun == TunMatch.Address)
                Log.Line("    按 LUID 认：" + (luidSame ? "两轮 LUID 都没变，应该也可行" : "LUID 变了，不行（除非有常驻程序跟着改规则）"));
            else
                Log.Line("    按地址认：" + (addrSame ? "两轮地址都没变，应该也可行" : "地址变了，不行（除非在配置里固定 TUN 地址）"));
            Log.Line("    网卡 GUID：" + (guidSame ? "两轮都没变" : "变了") + (changes.Count > 0 ? "（" + string.Join("，", changes) + "）" : ""));
            Log.Line("  普通权限读规则状态：" + userList);
        }

        static void GroupLine(int g)
        {
            List<Result> rs = Results.Where(r => r.Group == g).ToList();
            if (rs.Count == 0)
            {
                Log.Color(ConsoleColor.Yellow, "  [没测] " + GroupNames[g]);
                return;
            }
            int bad = rs.Count(r => !r.Pass);
            if (bad == 0) Log.Color(ConsoleColor.Green, "  [通过] " + GroupNames[g] + "（" + rs.Count + " 项）");
            else
            {
                Log.Color(ConsoleColor.Red, "  [没通过] " + GroupNames[g] + "（" + bad + " / " + rs.Count + " 项没通过）");
                foreach (Result r in rs.Where(r => !r.Pass)) Log.Line("      - " + r.Name);
            }
        }

        // ---------------------------------------------------------------- self-check (safe on any machine)

        /// <summary>
        /// Adds the same rules, each also limited to this program, and checks them with this program's
        /// own connections. Nothing else on the machine is affected.
        /// </summary>
        static int SelfCheck(Options o)
        {
            Native.CheckLayout();
            InstallCleanupHandlers();
            Log.Line("wfp-proto " + Version + " 自检（规则只对本程序自己生效）  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            Log.Line("结构大小核对：通过");
            Env env = Env.Detect(o.TunName);
            env.Print();
            if (o.Tun == TunMatch.Luid && env.Tun == null) return Stop(o, "按 LUID 认需要 TUN 网卡在。");
            bool wfBlocks = WinFirewall.CurrentBlocksOutbound();

            IPAddress gw = env.Gateway;
            Probe gw853Before = gw != null ? Net.Tcp(gw, 853, null, 3000) : null;
            if (gw853Before != null) Log.Line("规则打开前，连网关 " + gw + ":853：" + gw853Before.Text);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            try
            {
                _session = WfpSession.OpenDynamic();
                var plan = new Plan
                {
                    Tun = o.Tun,
                    TunV4 = env.Tun != null && env.Tun.V4 != null ? env.Tun.V4 : IPAddress.Parse("198.18.0.1"),
                    TunLuid = env.Tun != null ? env.Tun.Luid : 0,
                    SafeSelf = env.Self,
                };
                List<Rule> rules = RuleSet.Build(plan, _session);
                _session.Add(rules);
                Log.Line("已添加 " + _session.FilterCount + " 条规则（都只管本程序）。");

                WfpSession.ListResult lr = WfpSession.List();
                Record(0, "读回规则", lr.OpenError == 0 && lr.EnumError == 0 && lr.SubLayerFound && lr.Ours == rules.Count,
                       "子层" + (lr.SubLayerFound ? "在" : "不在") + "，原型规则 " + lr.Ours + " 条，系统共 " + lr.Total + " 条" +
                       (lr.OpenError != 0 || lr.EnumError != 0 ? "，错误 " + Native.Hex(lr.OpenError | lr.EnumError) : ""), rules.Count + " 条");

                Expect(0, "本机回环（127.0.0.1:" + port + "）", Net.Tcp(IPAddress.Loopback, port, null, 3000), Outcome.Ok);
                bool tunUp = env.Tun != null && env.Tun.Up && env.Tun.V4 != null;
                if (tunUp) Expect(0, "经 TUN 连 1.1.1.1:443（应放行）", Net.Tcp(IPAddress.Parse("1.1.1.1"), 443, null, 6000), Outcome.Ok);
                else Expect(0, "没有 TUN 时连 1.1.1.1:443（应被拦）", Net.Tcp(IPAddress.Parse("1.1.1.1"), 443, null, 6000), Outcome.Blocked);
                if (env.Phys != null)
                    Expect(0, "绑物理网卡连 1.1.1.1:443（应被拦" + (wfBlocks ? "；这台电脑的 Windows 防火墙本来也拦" : "") + "）",
                           Net.Tcp(IPAddress.Parse("1.1.1.1"), 443, env.Phys.V4, 6000), Outcome.Blocked);
                if (gw != null)
                {
                    Expect(0, "连网关 " + gw + ":853（DNS 端口，应被拦）", Net.Tcp(gw, 853, null, 3000), Outcome.Blocked);
                    ExpectNot(0, "连网关 " + gw + ":80（局域网，不应被拦）", Net.Tcp(gw, 80, null, 3000), Outcome.Blocked);
                }
            }
            finally
            {
                listener.Stop();
                if (_session != null) { _session.Dispose(); _session = null; }
            }
            Log.Line("临时会话已关闭。");
            WfpSession.ListResult after = WfpSession.List();
            Record(0, "关闭后没有残留", after.OpenError == 0 && after.EnumError == 0 && after.Ours == 0 && !after.SubLayerFound,
                   "原型规则 " + after.Ours + " 条，子层" + (after.SubLayerFound ? "还在" : "不在"), "0 条、子层不在");
            if (gw853Before != null)
                Record(0, "关闭后连网关 " + gw + ":853 回到原样", Net.Tcp(gw, 853, null, 3000).Outcome == gw853Before.Outcome, "", gw853Before.Text);

            int bad = Results.Count(r => !r.Pass);
            Log.Line();
            if (bad == 0) Log.Color(ConsoleColor.Green, "自检全部通过（" + Results.Count + " 项）。");
            else Log.Color(ConsoleColor.Red, "自检有 " + bad + " 项没通过。");
            Pause(o);
            return bad == 0 ? 0 : 1;
        }

        // ---------------------------------------------------------------- on / info / list

        static int On(Options o)
        {
            Native.CheckLayout();
            InstallCleanupHandlers();
            Env env = Env.Detect(o.TunName);
            env.Print();
            if (env.Tun == null || env.Tun.V4 == null) return Stop(o, "没找到 TUN 网卡。");
            if (env.CorePaths.Count == 0) return Stop(o, "没找到 Clash 内核。");
            _session = WfpSession.OpenDynamic();
            List<Rule> rules = RuleSet.Build(new Plan { Tun = o.Tun, TunV4 = env.Tun.V4, TunLuid = env.Tun.Luid, CorePaths = env.CorePaths }, _session);
            _session.Add(rules);
            PrintRules(rules);
            StartTimeout(o.Minutes);

            Adapter last = env.Tun;
            var watch = new Thread(() =>
            {
                while (true)
                {
                    Thread.Sleep(2000);
                    Adapter now = Net.FindTun(o.TunName);
                    string a = last != null && last.Up ? last.Identity : "没有";
                    string b = now != null && now.Up ? now.Identity : "没有";
                    if (a != b) Log.Color(ConsoleColor.Yellow, DateTime.Now.ToString("HH:mm:ss") + " TUN 变了：" + b);
                    last = now;
                }
            }) { IsBackground = true };
            watch.Start();

            Log.Color(ConsoleColor.Yellow, "规则开着（最多 " + o.Minutes + " 分钟）。随便试，按回车关闭规则。");
            Console.ReadLine();
            StopTimeout();
            _session.Dispose();
            _session = null;
            Log.Line("规则已关闭。");
            Pause(o);
            return 0;
        }

        static int Info(Options o)
        {
            Log.Line("wfp-proto " + Version + "（以" + (IsAdmin() ? "管理员" : "普通用户") + "身份运行）");
            Env env = Env.Detect(o.TunName);
            env.Print();
            Log.Line();
            Log.Line("全部网卡：");
            foreach (Adapter a in Net.All())
                Log.Line("  " + a.Name + "（" + a.Description + "）" + (a.Up ? "已连接" : "未连接") + " · " + a.Type + " · " + a.Identity +
                         (a.V4Gateways.Count > 0 ? " · 网关 " + string.Join(",", a.V4Gateways) : ""));
            return 0;
        }

        static int ListCommand()
        {
            bool admin = IsAdmin();
            WfpSession.ListResult r = WfpSession.List();
            Log.Line("以" + (admin ? "管理员" : "普通用户") + "身份读 WFP：");
            Log.Line("  打开引擎：" + (r.OpenError == 0 ? "成功" : "失败 " + Native.Hex(r.OpenError)));
            if (r.OpenError == 0)
            {
                Log.Line("  原型的子层：" + (r.SubLayerFound ? "在" : "不在（" + Native.Hex(r.SubLayerError) + "）"));
                Log.Line("  枚举规则：" + (r.EnumError == 0 ? "成功，系统共 " + r.Total + " 条，原型的 " + r.Ours + " 条" : "失败 " + Native.Hex(r.EnumError)));
            }
            Log.Line("RESULT admin=" + (admin ? 1 : 0) + " open=" + Native.Hex(r.OpenError) + " sublayer=" + (r.SubLayerFound ? "found" : Native.Hex(r.SubLayerError)) +
                     " enum=" + Native.Hex(r.EnumError) + " ours=" + r.Ours + " total=" + r.Total);
            Log.Line("END");
            return 0;
        }

        /// <summary>Runs "list" without administrator rights (through Explorer, which runs as the signed-in user) and reads its answer.</summary>
        static string ListAsUser(string self)
        {
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "clashguard-wfp-proto");
                Directory.CreateDirectory(dir);
                string outFile = Path.Combine(dir, "list-result.txt");
                string cmdFile = Path.Combine(dir, "list-as-user.cmd");
                if (File.Exists(outFile)) File.Delete(outFile);
                // cmd reads a batch file in the console's OEM code page.
                File.WriteAllText(cmdFile, "@echo off\r\n\"" + self + "\" list > \"" + outFile + "\" 2>&1\r\n",
                                  Encoding.GetEncoding((int)Native.GetOEMCP()));
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + cmdFile + "\"") { UseShellExecute = false });
                string text = null;
                for (int i = 0; i < 30; i++)
                {
                    Thread.Sleep(1000);
                    try { text = File.Exists(outFile) ? File.ReadAllText(outFile, Encoding.UTF8) : null; }
                    catch (IOException) { text = null; }
                    if (text != null && text.Contains("END")) break;
                }
                if (text == null || !text.Contains("RESULT")) return "没拿到结果（30 秒内普通权限的程序没有写回答案）";
                Match m = Regex.Match(text, @"RESULT admin=(\d) open=(\S+) sublayer=(\S+) enum=(\S+) ours=(\d+) total=(\d+)");
                if (!m.Success) return "结果看不懂：" + text.Trim();
                if (m.Groups[1].Value == "1") return "没测成：从资源管理器启动的程序也是管理员身份（UAC 可能关了）";
                if (m.Groups[2].Value != "0x00000000") return "读不到：打开 WFP 引擎失败 " + m.Groups[2].Value;
                if (m.Groups[3].Value == "0x00000005" && m.Groups[4].Value != "0x00000000")
                    return "能看出规则在不在，读不到内容：查子层返回「拒绝访问」（不在时返回「找不到」），列规则也是拒绝访问";
                if (m.Groups[4].Value != "0x00000000")
                    return "部分能读：子层" + (m.Groups[3].Value == "found" ? "能读到" : "读不到 " + m.Groups[3].Value) + "，规则列表读不到 " + m.Groups[4].Value;
                return "能读到：子层" + (m.Groups[3].Value == "found" ? "在" : "读不到 " + m.Groups[3].Value) + "，原型规则 " + m.Groups[5].Value + " 条";
            }
            catch (Exception e)
            {
                return "没测成：" + e.Message;
            }
        }

        // ---------------------------------------------------------------- helpers

        static void PrintRules(List<Rule> rules)
        {
            Log.Line("  已添加 " + rules.Count + " 条 WFP 规则（在同一个最高优先级的子层里，权重高的先判）：");
            foreach (var g in rules.GroupBy(r => r.Name + "|" + r.Weight + "|" + r.Permit))
            {
                Rule r = g.First();
                Log.Line("    权重 " + r.Weight.ToString().PadLeft(2) + "  " + (r.Permit ? "放行" : "拦截") + "  " + r.Name +
                         "（" + string.Join("、", g.Select(x => x.LayerName)) + "）");
            }
        }

        static Probe Retry(Func<Probe> f, int times, int delayMs)
        {
            Probe p = f();
            for (int i = 1; i < times && p.Outcome != Outcome.Ok; i++)
            {
                Thread.Sleep(delayMs);
                p = f();
            }
            return p;
        }

        static void Expect(int group, string name, Probe p, Outcome want)
        {
            Record(group, name, p.Outcome == want, p.Text, want == Outcome.Ok ? "通" : want == Outcome.Blocked ? "被拦" : "不通");
        }

        static void ExpectNot(int group, string name, Probe p, Outcome notWant)
        {
            Record(group, name, p.Outcome != notWant, p.Text, notWant == Outcome.Ok ? "不通" : "没被拦");
        }

        static void Record(int group, string name, bool pass, string got, string want)
        {
            Results.Add(new Result { Group = group, Name = name, Pass = pass });
            Log.Color(pass ? ConsoleColor.Green : ConsoleColor.Red,
                      "  [" + (pass ? "通过" : "没通过") + "] " + name + (got.Length > 0 ? "：" + got : "") + (pass ? "" : "；应该是：" + want));
        }

        static void Section(string title)
        {
            Log.Line();
            Log.Color(ConsoleColor.Cyan, "== " + title + " ==");
        }

        static void Ask(string text)
        {
            Log.Color(ConsoleColor.Yellow, ">> " + text);
            Console.ReadLine();
        }

        /// <summary>Waits for the TUN to go away (up = false) or to come back with an address (up = true).</summary>
        static Adapter WaitTun(string name, bool up)
        {
            while (true)
            {
                int limit = up ? 90 : 60;
                for (int i = 0; i < limit; i++)
                {
                    Adapter t = Net.FindTun(name);
                    bool isUp = t != null && t.Up && t.V4 != null;
                    if (isUp == up)
                    {
                        Log.Line(up ? "  TUN 网卡回来了。" : "  TUN 网卡已经没了。");
                        Thread.Sleep(up ? 4000 : 2000);  // let routes settle
                        return up ? Net.FindTun(name) ?? t : null;
                    }
                    Thread.Sleep(1000);
                }
                Ask(up ? "等了 90 秒 TUN 网卡还没出现。请确认「虚拟网卡模式」已经打开，然后按回车再等。"
                       : "等了 60 秒 TUN 网卡还在。请确认「虚拟网卡模式」已经关掉，然后按回车再等。");
            }
        }

        static void FlushDns()
        {
            try
            {
                using (Process p = Process.Start(new ProcessStartInfo("ipconfig", "/flushdns") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
                {
                    p.StandardOutput.ReadToEnd();
                    p.WaitForExit(10000);
                }
            }
            catch (Exception) { }
        }

        static string WriteReport()
        {
            string name = "WFP原型测试结果-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt";
            foreach (string dir in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName),
                Path.GetTempPath(),
            })
            {
                try
                {
                    string path = Path.Combine(dir, name);
                    File.WriteAllText(path, Log.Text, new UTF8Encoding(true));
                    return path;
                }
                catch (Exception) { }
            }
            return "（没能保存：桌面、程序目录和临时目录都写不进去）";
        }

        static int Stop(Options o, string why)
        {
            Log.Line();
            Log.Color(ConsoleColor.Red, why);
            Pause(o);
            return 1;
        }

        static void Pause(Options o)
        {
            if (o.NoPause) return;
            Console.WriteLine();
            Console.WriteLine("按回车关闭窗口。");
            Console.ReadLine();
        }

        static void StartTimeout(int minutes)
        {
            _timeout = new Timer(_ =>
            {
                Log.Color(ConsoleColor.Red, "已经开了 " + minutes + " 分钟，自动关闭规则并退出。");
                Cleanup();
                try { WriteReport(); } catch (Exception) { }
                Environment.Exit(3);
            }, null, minutes * 60000, Timeout.Infinite);
        }

        static void StopTimeout()
        {
            if (_timeout != null) { _timeout.Dispose(); _timeout = null; }
        }

        /// <summary>Undoes everything this run changed: the WFP session, the test firewall rule, the firewall on/off state.</summary>
        static void Cleanup()
        {
            lock (CleanupLock)
            {
                if (_wfRuleAdded)
                {
                    WinFirewall.RemoveRule();
                    _wfRuleAdded = false;
                }
                if (_wfSaved != null)
                {
                    try { WinFirewall.Restore(_wfSaved); } catch (Exception) { }
                    _wfSaved = null;
                }
                if (_session != null)
                {
                    _session.Dispose();
                    _session = null;
                }
            }
        }

        static void InstallCleanupHandlers()
        {
            Console.CancelKeyPress += (s, e) =>
            {
                e.Cancel = true;
                Log.Color(ConsoleColor.Yellow, "收到 Ctrl+C，正在关闭规则……");
                Cleanup();
                Environment.Exit(130);
            };
            // Closing the window, signing out, shutting down: undo the firewall changes in the seconds Windows allows.
            _ctrlHandler = type =>
            {
                if (type == 2 || type == 5 || type == 6) Cleanup();
                return false;
            };
            Native.SetConsoleCtrlHandler(_ctrlHandler, true);
            AppDomain.CurrentDomain.ProcessExit += (s, e) => Cleanup();
        }

        static bool IsAdmin()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        static int Elevate(string[] args, Options o)
        {
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            string line = string.Join(" ", args.Select(a => a.Length == 0 || a.IndexOfAny(new[] { ' ', '"' }) >= 0 ? "\"" + a.Replace("\"", "\\\"") + "\"" : a));
            try
            {
                Process.Start(new ProcessStartInfo(exe, line) { UseShellExecute = true, Verb = "runas" });
                return 0;
            }
            catch (Win32Exception)
            {
                Console.WriteLine("没有得到管理员权限，已取消。这个测试要管理员身份才能加 WFP 规则。");
                Pause(o);
                return 1;
            }
        }
    }
}
