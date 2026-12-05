using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ClashGuard
{
    /// <summary>One "- ..." entry of a top-level YAML list (proxies or proxy-groups).</summary>
    sealed class YamlItem
    {
        public int Start, End, ContentEnd, Indent;
        public bool Flow;
        public readonly Dictionary<string, string> Keys = new Dictionary<string, string>(StringComparer.Ordinal);
        // proxy-groups only: the "proxies:" member list
        public readonly List<string> Members = new List<string>();
        public readonly List<int> MemberLines = new List<int>();
        public int MembersFlowLine = -1;

        public string Get(string k) { string v; return Keys.TryGetValue(k, out v) ? v : ""; }
        public string Name { get { return Get("name"); } }
        public int Port
        {
            get { int p; int.TryParse(Get("port"), NumberStyles.Integer, CultureInfo.InvariantCulture, out p); return p; }
        }
    }

    /// <summary>One member of the jump group (a jump node or the dead node). Which one is in use is runtime state.</summary>
    sealed class JumpEntry
    {
        public string Name = "", Type = "", Server = "";
        public int Port;
        // InUse: the core uses it now. Pending: picked, used after 保存并生效.
        public bool Dead, IsProxy, InUse, Pending;

        public override string ToString()
        {
            string s = Dead ? Name + L.T("    （验收测试 9 用的死节点，不会被选用，不能删）", "    (the dead node for acceptance check 9: never picked, cannot be deleted)")
                     : !IsProxy ? Name + L.T("    （是一个组）", "    (a group)")
                     : Name + "    " + Type + " · " + Server + ":" + Port.ToString(CultureInfo.InvariantCulture);
            return Mark(InUse, Pending, s);
        }

        internal static string Mark(bool inUse, bool pending, string s)
        {
            return (inUse ? "● " : pending ? "○ " : "    ") + s + (inUse ? L.T("    （正在用）", "    (in use)") : pending ? L.T("    （保存后用）", "    (used after saving)") : "");
        }
    }

    sealed class RouteEntry
    {
        public int Line;
        public string Host = "";
        public bool IsExit;

        public override string ToString() { return Host + (IsExit ? L.T("    （住宅出口的地址，不能删）", "    (a residential exit's address: cannot be deleted)") : ""); }
    }

    /// <summary>
    /// One residential SOCKS5 of the exit group (reached through the jump). Which one is
    /// in use is runtime state (the core's selection).
    /// </summary>
    sealed class ExitEntry
    {
        public string Name = "", Host = "", User = "";
        public int Port;
        public bool InUse, Pending;

        public override string ToString()
        {
            string s = Name + L.T("    住宅 SOCKS5 · ", "    residential SOCKS5 · ") + Host + ":" + Port.ToString(CultureInfo.InvariantCulture) +
                       (User.Length > 0 ? L.T(" · 账号 ", " · user ") + User : L.T(" · 无账号", " · no user"));
            return JumpEntry.Mark(InUse, Pending, s);
        }
    }

    /// <summary>
    /// Edits the Clash Verge profile in use, in place: the jump nodes, the
    /// residential exits (a select group of SOCKS5 nodes that all take the same
    /// way out; one is in use at a time), and the rules that send other residential servers (the
    /// ones anti-detect browsers such as AdsPower connect to directly) through the
    /// jump. Every other line (rules, DNS, TUN, comments) stays byte-for-byte as it
    /// was. It reads the block-style YAML that ClashGuard, AI deploys and Clash
    /// Verge write, and refuses anything it does not recognise instead of guessing.
    /// </summary>
    sealed class ProfileEditor
    {
        public readonly string FilePath;
        readonly byte[] _originalBytes;
        readonly string _newline;
        readonly bool _bom;
        readonly List<string> _lines;
        public readonly List<string> Changes = new List<string>();

        // Analysis, refreshed after every edit.
        public string Problem { get; private set; }
        public string JumpProblem { get; private set; }
        public bool Chain { get; private set; }
        public string ExitGroup { get; private set; }
        public string JumpGroup { get; private set; }
        public string RouteTarget { get; private set; }
        // The exit group may also hold the jump group itself: selecting it there is
        // 「只用跳板」 (本机 → 跳板 → 网站, no residential), through whichever jump the jump
        // group has selected. LegacyJumpExits: jump nodes put in the exit group one by one
        // (an earlier dev build did that); AddJumpOnlyOption replaces them with the group.
        public bool JumpOnlyOption { get; private set; }
        // No "NETWORK,UDP,REJECT" rule: a profile made before the templates had UDP rules,
        // where UDP to overseas sites leaves DIRECT with the real IP (see AddUdpGuard).
        public bool UdpGuardMissing { get; private set; }
        public readonly List<string> LegacyJumpExits = new List<string>();
        // Every member of the exit group, in order (residentials, the jump group, legacy jumps).
        public readonly List<string> ExitMembers = new List<string>();
        // The first residential of the exit group (the only one, unless the user added more).
        public string ExitName { get; private set; }
        public string ExitHost { get; private set; }
        public int ExitPort { get; private set; }
        public string ExitUser { get; private set; }
        public readonly List<ExitEntry> Exits = new List<ExitEntry>();
        // Deployed with 「只用跳板」 and no residential added yet: the exit group holds only the jump group.
        public bool NoResidential { get { return Problem == null && Exits.Count == 0; } }
        public readonly List<JumpEntry> Jumps = new List<JumpEntry>();
        public readonly List<RouteEntry> Routes = new List<RouteEntry>();

        YamlItem _res;
        List<YamlItem> _exits = new List<YamlItem>();
        List<YamlItem> _proxies, _groups;
        readonly List<int> _ruleLines = new List<int>();
        readonly List<string> _rules = new List<string>();
        int _rulesKey;

        public bool Dirty { get { return Changes.Count > 0; } }
        public IEnumerable<string> ProxyNames { get { return (_proxies ?? new List<YamlItem>()).Select(p => p.Name); } }
        public IEnumerable<string> GroupNames { get { return (_groups ?? new List<YamlItem>()).Select(g => g.Name); } }

        public ProfileEditor(string path, byte[] bytes)
        {
            FilePath = path;
            _originalBytes = bytes;
            _bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            string text = new UTF8Encoding(false).GetString(bytes, _bom ? 3 : 0, bytes.Length - (_bom ? 3 : 0));
            _newline = text.Contains("\r\n") ? "\r\n" : "\n";
            _lines = text.Replace("\r\n", "\n").Split('\n').ToList();
            Analyze();
        }

        public static ProfileEditor Load(string path) { return new ProfileEditor(path, File.ReadAllBytes(path)); }

        public string ToText() { return string.Join(_newline, _lines); }

        public byte[] ToBytes()
        {
            byte[] body = new UTF8Encoding(false).GetBytes(ToText());
            if (!_bom) return body;
            var all = new byte[body.Length + 3];
            all[0] = 0xEF; all[1] = 0xBB; all[2] = 0xBF;
            Buffer.BlockCopy(body, 0, all, 3, body.Length);
            return all;
        }

        public byte[] OriginalBytes { get { return _originalBytes; } }

        /// <summary>True when the file on disk is no longer what this editor loaded.</summary>
        public bool ChangedOnDisk()
        {
            try { return !File.ReadAllBytes(FilePath).SequenceEqual(_originalBytes); }
            catch { return true; }
        }

        // ------------------------------------------------------------ edits

        /// <summary>
        /// Adds a jump. The same account on the same server is refused; another account on
        /// the same server (its own password or uuid) is added, since one account can expire
        /// or run out while the other still works. Returns the jump it shares the server with, or null.
        /// </summary>
        public string AddJump(JumpNode n)
        {
            RequireJumps();
            string sameServer = null;
            foreach (JumpEntry j in Jumps)
            {
                if (!j.IsProxy || j.Dead || !string.Equals(j.Server, n.Host, StringComparison.OrdinalIgnoreCase) ||
                    j.Port != n.Port || !string.Equals(j.Type, n.Protocol, StringComparison.OrdinalIgnoreCase)) continue;
                if (SameAccount(Proxy(j.Name), n))
                    throw new InvalidOperationException(L.T("这个跳板已经在列表里了（「", "This jump is on the list already (\"") + j.Name + L.T("」，服务器和密码都一样）", "\", same server and password)"));
                if (sameServer == null) sameServer = j.Name;
            }
            var used = new HashSet<string>(AllNames(), StringComparer.OrdinalIgnoreCase);
            foreach (string r in new[] { "DIRECT", "REJECT", "REJECT-DROP", "PASS", "COMPATIBLE", "GLOBAL" }) used.Add(r);
            string baseName = Regex.Replace(n.Name ?? "", @"\s+", " ").Trim();
            if (baseName.Length == 0) baseName = "跳板";
            if (baseName.Length > 40) baseName = baseName.Substring(0, 40).Trim();
            string name = baseName;
            for (int k = 2; used.Contains(name); k++) name = baseName + "-" + k;
            n.Name = name;

            int indent = _proxies.Count > 0 ? _proxies[0].Indent : 2;
            List<string> block = n.ToYaml().TrimEnd('\n').Split('\n')
                .Select(l => new string(' ', indent) + l.Substring(2)).ToList();
            _lines.InsertRange(JumpInsertPoint(), block);
            Analyze();
            YamlItem jg = Group(JumpGroup);
            AddMember(jg, name, jg.Members.FindIndex(m => Jumps.Any(j => j.Dead && j.Name == m)));
            Analyze();
            Changes.Add(L.T("加跳板「", "Add jump \"") + name + L.T("」（", "\" (") + n.Summary + (sameServer != null ? L.T("，和「", ", on the same server as \"") + sameServer + L.T("」同一台服务器、不同账号", "\" with another account") : "") + L.T("）", ")"));
            return sameServer;
        }

        /// <summary>Same credential: the uuid (vless, vmess) or the password (the others).</summary>
        static bool SameAccount(YamlItem p, JumpNode n)
        {
            if (p == null) return true;
            foreach (string key in new[] { "uuid", "password" })
            {
                string mine = n.Field(key);
                if (mine != null) return mine == p.Get(key);
            }
            return true;
        }

        /// <summary>
        /// Makes 「只用跳板」 possible: puts the jump group itself into the exit group, so
        /// selecting it there sends traffic out through the jump in use (本机 → 跳板 → 网站),
        /// without a residential. Which jump stays one choice, in the jump group. The
        /// residentials stay. Jump nodes an earlier build put in the exit group one by one
        /// are replaced by the group.
        /// </summary>
        public void AddJumpOnlyOption()
        {
            RequireJumps();
            if (JumpOnlyOption && LegacyJumpExits.Count == 0) throw new InvalidOperationException(L.T("已经可以「直连」（只走跳板）了", "Direct (through the jump only) is available already"));
            YamlItem eg = Group(ExitGroup);
            string type = eg.Get("type");
            if (!string.Equals(type, "select", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L.T("海外出口组「", "The overseas exit group \"") + ExitGroup + L.T("」是 ", "\" is of type ") + (type.Length > 0 ? type : L.T("未知", "unknown")) +
                    L.T(" 类型，放几项会自己换 IP。要「直连」（只走跳板），先在 Clash Verge 里把这个组改成 select（手动选）", ", which changes IP by itself when it holds several. For Direct (through the jump only), first change this group to select (manual) in Clash Verge"));
            var legacy = new List<string>(LegacyJumpExits);
            bool had = JumpOnlyOption;
            Mutate(() =>
            {
                if (legacy.Count > 0)
                {
                    RemoveExitMembers(legacy);
                    Analyze();
                    if (Problem != null) throw new InvalidOperationException(L.T("加「直连」失败：", "Adding Direct failed: ") + Problem);
                }
                if (!had) AddMember(Group(ExitGroup), JumpGroup, -1);
                Analyze();
                if (Problem != null || !JumpOnlyOption || LegacyJumpExits.Count > 0)
                    throw new InvalidOperationException(L.T("加「直连」失败：", "Adding Direct failed: ") + (Problem ?? L.T("海外出口组没对上", "the overseas exit group does not match")));
            });
            if (!had) Changes.Add(L.T("加出口方式「直连」（只走跳板：海外出口组里加上「", "Add the Direct mode (through the jump only: the overseas exit group gets the \"") + JumpGroup + L.T("」组）", "\" group)"));
            if (legacy.Count > 0)
                Changes.Add(L.T("海外出口组里单独放的跳板「", "Jumps placed on their own in the overseas exit group (\"") + string.Join(L.T("」「", "\", \""), legacy) + L.T("」去掉（旧写法，现在用「", "\") removed (the old way; now the \"") + JumpGroup + L.T("」组代替）", "\" group does it)"));
        }

        /// <summary>Takes 「只用跳板」 out again: the jump group (and any jump node) leaves the exit group.</summary>
        public void RemoveJumpOnlyOption()
        {
            RequireOk();
            if (!JumpOnlyOption && LegacyJumpExits.Count == 0) throw new InvalidOperationException(L.T("现在没有「直连」", "There is no Direct now"));
            if (_exits.Count == 0) throw new InvalidOperationException(L.T("还没有住宅出口，「直连」去不掉（先在「住宅出口」里加一个住宅）", "There is no residential exit yet, so Direct cannot go (add a residential under Residential exits first)"));
            var names = new List<string>(LegacyJumpExits);
            if (JumpOnlyOption) names.Add(JumpGroup);
            Mutate(() =>
            {
                RemoveExitMembers(names);
                Analyze();
                if (Problem != null || JumpOnlyOption || LegacyJumpExits.Count > 0)
                    throw new InvalidOperationException(L.T("去掉「直连」失败：", "Removing Direct failed: ") + (Problem ?? L.T("还在海外出口组里", "it is still in the overseas exit group")));
            });
            Changes.Add(L.T("去掉出口方式「直连」（海外出口组里只留住宅）", "Remove the Direct mode (only residentials stay in the overseas exit group)"));
        }

        /// <summary>Removes members from the exit group (the nodes and groups themselves stay).</summary>
        void RemoveExitMembers(ICollection<string> names)
        {
            YamlItem g = Group(ExitGroup);
            if (g.MembersFlowLine >= 0) RewriteFlowMembers(g.MembersFlowLine, g.Members.Where(m => !names.Contains(m)).ToList());
            else
                for (int i = g.Members.Count - 1; i >= 0; i--)
                    if (names.Contains(g.Members[i])) _lines.RemoveAt(g.MemberLines[i]);
        }

        public void RemoveJump(string name)
        {
            RequireJumps();
            JumpEntry e = Jumps.FirstOrDefault(j => j.Name == name);
            if (e == null) throw new InvalidOperationException(L.T("跳板组里没有「", "The jump group has no \"") + name + L.T("」", "\""));
            if (e.Dead) throw new InvalidOperationException(L.T("「", "\"") + name + L.T("」是验收测试 9 用的死节点，不能删", "\" is the dead node for acceptance check 9 and cannot be deleted"));
            if (Jumps.Count(j => !j.Dead) <= 1) throw new InvalidOperationException(L.T("至少要留一个跳板", "At least one jump must stay"));
            if (_rules.Any(r => RuleTarget(r) == name))
                throw new InvalidOperationException(L.T("有规则直接指向「", "A rule points straight at \"") + name + L.T("」，这种配置请在 Clash Verge 里手动改", "\"; change a profile like this in Clash Verge by hand"));
            YamlItem p = e.IsProxy ? Proxy(name) : null;
            if (p != null && _proxies.Any(x => x != p && x.Get("dialer-proxy") == name))
                throw new InvalidOperationException(L.T("有节点把「", "A node uses \"") + name + L.T("」当作 dialer-proxy，这种配置请在 Clash Verge 里手动改", "\" as its dialer-proxy; change a profile like this in Clash Verge by hand"));

            var deletes = new List<int>();
            foreach (YamlItem g in _groups)
            {
                if (!g.Members.Contains(name)) continue;
                if (g.Members.Count == 1) throw new InvalidOperationException(L.T("组「", "The group \"") + g.Name + L.T("」里只剩「", "\" holds only \"") + name + L.T("」，删了这个组就空了", "\", so deleting it would leave the group empty"));
                if (g.MembersFlowLine >= 0) RewriteFlowMembers(g.MembersFlowLine, g.Members.Where(m => m != name).ToList());
                else for (int i = 0; i < g.Members.Count; i++) if (g.Members[i] == name) deletes.Add(g.MemberLines[i]);
            }
            if (p != null) for (int i = p.Start; i < p.ContentEnd; i++) deletes.Add(i);
            bool wasExit = LegacyJumpExits.Contains(name);
            foreach (int i in deletes.Distinct().OrderByDescending(x => x)) _lines.RemoveAt(i);
            Analyze();
            Changes.Add(L.T("删跳板「", "Delete jump \"") + name + L.T("」", "\"") + (wasExit ? L.T("（也从海外出口组去掉）", " (also out of the overseas exit group)") : ""));
        }

        /// <summary>Replaces the first (usually the only) residential exit.</summary>
        public void ReplaceExit(Residential r)
        {
            RequireOk();
            if (_exits.Count == 0) throw new InvalidOperationException(L.T("还没有住宅出口可以更换（现在是直连，只走跳板），用「添加为新出口」", "There is no residential exit to replace (it is Direct now, through the jump only); use Add as new exit"));
            ReplaceExit(ExitName, r);
        }

        /// <summary>
        /// Points one residential exit at another SOCKS5. Keeps its name and its
        /// dialer-proxy, so the exit group, the chain, the selection and the tests stay the same.
        /// The old address keeps its route rule (a browser may still use it).
        /// </summary>
        public void ReplaceExit(string name, Residential r)
        {
            RequireOk();
            YamlItem p = _exits.FirstOrDefault(x => x.Name == name);
            if (p == null) throw new InvalidOperationException(L.T("住宅出口里没有「", "Residential exits have no \"") + name + L.T("」", "\""));
            if (SameServer(p, r) && r.Password == p.Get("password"))
                throw new InvalidOperationException(L.T("和「", "It is set up exactly like \"") + name + L.T("」现在的设置一模一样", "\" already"));
            YamlItem dup = _exits.FirstOrDefault(x => x != p && SameServer(x, r));
            if (dup != null) throw new InvalidOperationException(L.T("这个住宅已经是住宅出口「", "This residential is already the residential exit \"") + dup.Name + L.T("」了", "\""));
            List<string> block = ExitBlock(p, p.Name, r);
            Mutate(() =>
            {
                _lines.RemoveRange(p.Start, p.ContentEnd - p.Start);
                _lines.InsertRange(p.Start, block);
                Analyze();
                if (!Routes.Any(x => SameHost(x.Host, r.Host)))
                {
                    InsertRoute(r.Host);
                    Analyze();
                }
                if (Problem != null) throw new InvalidOperationException(L.T("换住宅出口失败：", "Replacing the residential exit failed: ") + Problem);
            });
            string hp = r.Host + ":" + r.Port.ToString(CultureInfo.InvariantCulture);
            Changes.Add(Exits.Count > 1 ? L.T("住宅出口「", "Residential exit \"") + name + L.T("」换成 ", "\" becomes ") + hp : L.T("住宅出口换成 ", "Residential exit becomes ") + hp);
        }

        /// <summary>
        /// Adds another residential to the exit group, written like the first one
        /// (same dialer-proxy, so the same chain). It is not used until it is selected;
        /// the exit group must be a select group so nothing switches IP by itself.
        /// The first one of a 「只用跳板」 deploy goes through the jump group, after the jumps.
        /// </summary>
        public string AddExit(Residential r)
        {
            RequireOk();
            if (_exits.Count == 0) RequireJumps();
            YamlItem eg = Group(ExitGroup);
            string type = eg.Get("type");
            if (!string.Equals(type, "select", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L.T("海外出口组「", "The overseas exit group \"") + ExitGroup + L.T("」是 ", "\" is of type ") + (type.Length > 0 ? type : L.T("未知", "unknown")) +
                    L.T(" 类型，放几个住宅会自己换 IP。要加住宅出口，先在 Clash Verge 里把这个组改成 select（手动选）", ", which changes IP by itself when it holds several residentials. To add a residential exit, first change this group to select (manual) in Clash Verge"));
            YamlItem dup = _exits.FirstOrDefault(x => SameServer(x, r));
            if (dup != null) throw new InvalidOperationException(L.T("这个住宅已经是住宅出口「", "This residential is already the residential exit \"") + dup.Name + L.T("」了", "\""));

            var used = new HashSet<string>(AllNames(), StringComparer.OrdinalIgnoreCase);
            foreach (string s in new[] { "DIRECT", "REJECT", "REJECT-DROP", "PASS", "COMPATIBLE", "GLOBAL" }) used.Add(s);
            // The template's name, or 住宅 when the deploy used Chinese names (跳板 / 海外出口).
            string baseName = _res != null ? Regex.Replace(ExitName, @"-\d+$", "")
                            : Regex.IsMatch(ExitGroup + JumpGroup, @"[^\x00-\x7F]") ? "住宅" : "ResidentialSOCKS5";
            string name = UniqueName(baseName.Length > 0 ? baseName : "住宅", used);
            int at;
            List<string> block;
            if (_res != null)
            {
                at = _exits.OrderBy(x => x.Start).Last().ContentEnd;
                block = ExitBlock(_res, name, r);
            }
            else
            {
                YamlItem like = _proxies.First(p => Jumps.Any(j => j.Name == p.Name && !j.Dead));
                at = JumpInsertPoint();
                block = ExitBlock(like, name, r);
                block.RemoveAll(l => Regex.IsMatch(l, @"^\s*(udp|dialer-proxy):"));
                string pad2 = new string(' ', KeyCol(like));
                block.Add(pad2 + "udp: false");
                block.Add(pad2 + "dialer-proxy: " + Yaml.Q(JumpGroup));
            }
            Mutate(() =>
            {
                _lines.InsertRange(at, block);
                Analyze();
                YamlItem g = Group(ExitGroup);
                // After the last residential, before 「只用跳板」.
                AddMember(g, name, g.Members.FindIndex(m => !Exits.Any(x => x.Name == m)));
                Analyze();
                if (Problem == null && !Routes.Any(x => SameHost(x.Host, r.Host)))
                {
                    InsertRoute(r.Host);
                    Analyze();
                }
                if (Problem != null || !Exits.Any(x => x.Name == name))
                    throw new InvalidOperationException(L.T("加住宅出口失败：", "Adding the residential exit failed: ") + (Problem ?? L.T("海外出口组没对上", "the overseas exit group does not match")));
            });
            Changes.Add(L.T("加住宅出口「", "Add residential exit \"") + name + L.T("」（", "\" (") + r.Host + ":" + r.Port.ToString(CultureInfo.InvariantCulture) + L.T("）", ")"));
            return name;
        }

        /// <summary>
        /// Removes one residential from the exit group (at least one stays, unless
        /// 「只用跳板」 is there to fall back on). Its address keeps its route rule, like a
        /// replaced exit.
        /// </summary>
        public void RemoveExit(string name)
        {
            RequireOk();
            if (name == JumpGroup || LegacyJumpExits.Contains(name)) { RemoveJumpOnlyOption(); return; }
            YamlItem p = _exits.FirstOrDefault(x => x.Name == name);
            if (p == null) throw new InvalidOperationException(L.T("住宅出口里没有「", "Residential exits have no \"") + name + L.T("」", "\""));
            if (_exits.Count <= 1 && !JumpOnlyOption)
                throw new InvalidOperationException(L.T("至少要留一个住宅出口（想换成别的住宅，用「更换选中的」）", "At least one residential exit must stay (to switch to another residential, use Replace selected)"));
            YamlItem eg = Group(ExitGroup);
            if (UsedElsewhere(name, eg))
                throw new InvalidOperationException(L.T("「", "\"") + name + L.T("」在别的地方也用到了（别的组、规则或 DNS），这种配置请在 Clash Verge 里手动改", "\" is used elsewhere too (other groups, rules or DNS); change a profile like this in Clash Verge by hand"));
            string hp = p.Get("server") + ":" + p.Port.ToString(CultureInfo.InvariantCulture);
            Mutate(() =>
            {
                var deletes = new List<int>();
                if (eg.MembersFlowLine >= 0) RewriteFlowMembers(eg.MembersFlowLine, eg.Members.Where(m => m != name).ToList());
                else deletes.Add(eg.MemberLines[eg.Members.IndexOf(name)]);
                for (int i = p.Start; i < p.ContentEnd; i++) deletes.Add(i);
                foreach (int i in deletes.Distinct().OrderByDescending(x => x)) _lines.RemoveAt(i);
                Analyze();
                if (Problem != null || Exits.Any(x => x.Name == name))
                    throw new InvalidOperationException(L.T("删住宅出口失败：", "Deleting the residential exit failed: ") + (Problem ?? L.T("还在海外出口组里", "it is still in the overseas exit group")));
            });
            Changes.Add(L.T("删住宅出口「", "Delete residential exit \"") + name + L.T("」（", "\" (") + hp + L.T("）", ")"));
        }

        public string AddRoute(string input)
        {
            RequireOk();
            string host = RouteHost(input);
            if (Routes.Any(x => SameHost(x.Host, host))) throw new InvalidOperationException(host + L.T(" 已经在列表里了", " is on the list already"));
            InsertRoute(host);
            Analyze();
            Changes.Add(L.T("加住宅地址 ", "Add residential address ") + host);
            return host;
        }

        public const string UdpNtpRule = "AND,((NETWORK,UDP),(DST-PORT,123)),DIRECT";
        public const string UdpOverseasRule = "AND,((NETWORK,UDP),(GEOSITE,geolocation-!cn)),REJECT";
        public const string UdpRejectRule = "NETWORK,UDP,REJECT";

        static bool IsUdpReject(string rule)
        {
            return Regex.IsMatch(rule, @"^NETWORK\s*,\s*UDP\s*,\s*REJECT(-DROP)?\s*$", RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// Adds the UDP rules of config\guard*.example.yaml to a profile made before them. The
        /// residential SOCKS5 is TCP only, and the core skips a rule whose proxy cannot carry
        /// UDP; past the last rule it sends the packet DIRECT. So QUIC, WebRTC and game traffic
        /// to overseas sites left with the real IP. After this, UDP that would go overseas is
        /// refused (right before the geolocation-!cn rule, and right before MATCH for the rest);
        /// NTP stays direct so Windows keeps its clock.
        /// </summary>
        public void AddUdpGuard()
        {
            RequireOk();
            if (!UdpGuardMissing) throw new InvalidOperationException(L.T("已经有 UDP 防漏规则了", "The UDP leak rules are there already"));
            Mutate(() =>
            {
                string prefix = Regex.Match(_lines[_ruleLines[0]], @"^\s*-\s*").Value;
                int geo = -1;
                for (int i = 0; i < _rules.Count; i++)
                    if (Regex.IsMatch(_rules[i], @"^GEOSITE\s*,\s*geolocation-!cn\s*,", RegexOptions.IgnoreCase)) { geo = _ruleLines[i]; break; }
                int match = _ruleLines[_ruleLines.Count - 1];
                _lines.Insert(match, prefix + UdpRejectRule);
                if (geo >= 0 && geo < match)
                {
                    _lines.Insert(geo, prefix + UdpOverseasRule);
                    _lines.Insert(geo, prefix + UdpNtpRule);
                }
                else _lines.Insert(match, prefix + UdpNtpRule);
                Analyze();
                if (Problem != null || UdpGuardMissing)
                    throw new InvalidOperationException(L.T("补 UDP 规则失败：", "Adding the UDP rules failed: ") + (Problem ?? L.T("规则没写进去", "the rules did not go in")));
            });
            Changes.Add(L.T("补上 UDP 防漏规则：去海外的 UDP（QUIC、WebRTC 等）改成拒绝，不再绕过住宅、不经代理漏出真实 IP；对时（NTP）照常不走代理", "Add the UDP leak rules: overseas UDP (QUIC, WebRTC and so on) is rejected, so it no longer goes around the residential or leaks the real IP outside the proxy; time sync (NTP) still goes direct"));
        }

        public void RemoveRoute(string host)
        {
            RequireOk();
            RouteEntry r = Routes.FirstOrDefault(x => SameHost(x.Host, host));
            if (r == null) throw new InvalidOperationException(L.T("列表里没有 ", "The list has no ") + host);
            if (r.IsExit)
            {
                ExitEntry x = Exits.First(e => SameHost(e.Host, r.Host));
                throw new InvalidOperationException(L.T("这是住宅出口「", "This is the address of residential exit \"") + x.Name + L.T("」的地址，不能删（把那个住宅出口换掉或删掉以后，就可以删了）", "\" and cannot be deleted (replace or delete that residential exit first)"));
            }
            _lines.RemoveAt(r.Line);
            Analyze();
            Changes.Add(L.T("删住宅地址 ", "Delete residential address ") + host);
        }

        /// <summary>
        /// Chain → direct, giving the layout of config\guard.direct.example.yaml: the
        /// residential exit loses its dialer-proxy, the residential route rules go
        /// DIRECT, and the jump group with its nodes and the dead node is removed (a
        /// node something else still uses stays). Refuses when anything other than
        /// the exit and those route rules uses the jump group.
        /// </summary>
        public void SwitchToDirect()
        {
            RequireJumps();
            if (_exits.Count == 0) throw new InvalidOperationException(L.T("还没有住宅出口，改不了只用住宅（只用住宅是本机直接连住宅）。先在「住宅出口」里加一个住宅", "There is no residential exit yet, so Residential only is not possible (it means this PC connects to the residential directly). Add a residential under Residential exits first"));
            if (!JumpOnlyOption && LegacyJumpExits.Count == 0) { SwitchToDirectNow(); return; }
            // 「只用跳板」 goes with the jumps.
            var names = new List<string>(LegacyJumpExits);
            if (JumpOnlyOption) names.Add(JumpGroup);
            Mutate(() =>
            {
                RemoveExitMembers(names);
                Analyze();
                if (Problem != null) throw new InvalidOperationException(L.T("改成只用住宅失败：", "Switching to Residential only failed: ") + Problem);
                SwitchToDirectNow();
            });
            Changes[Changes.Count - 1] += L.T("，出口方式「直连」也去掉", ", and the Direct mode goes too");
        }

        void SwitchToDirectNow()
        {
            RequireJumps();
            string g = JumpGroup;
            YamlItem jg = Group(g);
            var routeLines = new HashSet<int>(Routes.Select(r => r.Line));
            for (int i = 0; i < _rules.Count; i++)
                if (RuleTarget(_rules[i]) == g && !routeLines.Contains(_ruleLines[i]))
                    throw new InvalidOperationException(L.T("规则「", "The rule \"") + _rules[i] + L.T("」指向跳板组「", "\" points at the jump group \"") + g + L.T("」，这种配置请在 Clash Verge 里手动改", "\"; change a profile like this in Clash Verge by hand"));
            YamlItem other = _groups.FirstOrDefault(x => x != jg && x.Members.Contains(g));
            if (other != null) throw new InvalidOperationException(L.T("组「", "The group \"") + other.Name + L.T("」里用到了跳板组「", "\" uses the jump group \"") + g + L.T("」，这种配置请在 Clash Verge 里手动改", "\"; change a profile like this in Clash Verge by hand"));
            YamlItem dialing = _proxies.FirstOrDefault(p => !_exits.Contains(p) && p.Get("dialer-proxy") == g);
            if (dialing != null) throw new InvalidOperationException(L.T("节点「", "The node \"") + dialing.Name + L.T("」也经过跳板组「", "\" also goes through the jump group \"") + g + L.T("」，这种配置请在 Clash Verge 里手动改", "\"; change a profile like this in Clash Verge by hand"));
            if (UsedOutsideSections(g)) throw new InvalidOperationException(L.T("DNS 或规则集里用到了跳板组「", "DNS or a rule set uses the jump group \"") + g + L.T("」，这种配置请在 Clash Verge 里手动改", "\"; change a profile like this in Clash Verge by hand"));
            var dialerLines = new List<int>();
            foreach (YamlItem x in _exits)
            {
                int dl = KeyLineIndex(x, "dialer-proxy");
                if (x.Flow || dl <= x.Start) throw new InvalidOperationException(L.T("住宅节点「", "The residential node \"") + x.Name + L.T("」的写法认不出来，这种配置请在 Clash Verge 里手动改", "\" is written in a way ClashGuard does not know; change a profile like this in Clash Verge by hand"));
                dialerLines.Add(dl);
            }

            var removed = new List<string>();
            Mutate(() =>
            {
                var deletes = new List<int>(dialerLines);
                for (int i = jg.Start; i < jg.ContentEnd; i++) deletes.Add(i);
                foreach (string m in jg.Members.Distinct())
                {
                    YamlItem p = Proxy(m);
                    if (p == null || _exits.Contains(p) || UsedElsewhere(m, jg)) continue;
                    for (int i = p.Start; i < p.ContentEnd; i++) deletes.Add(i);
                    if (!Jumps.Any(j => j.Name == m && j.Dead)) removed.Add(m);
                }
                foreach (RouteEntry r in Routes) RetargetRule(r.Line, "DIRECT");
                foreach (int i in deletes.Distinct().OrderByDescending(x => x)) _lines.RemoveAt(i);
                Analyze();
                if (Problem != null || Chain) throw new InvalidOperationException(L.T("改成只用住宅失败：", "Switching to Residential only failed: ") + (Problem ?? L.T("住宅还在经过跳板", "the residential still goes through the jump")));
            });
            Changes.Add(L.T("改成只用住宅（本机直接连住宅，不经过跳板）", "Switch to Residential only (this PC connects to the residential directly, not through a jump)") + (removed.Count > 0 ? L.T("，删掉跳板「", ", deleting jumps \"") + string.Join(L.T("」「", "\", \""), removed) + L.T("」", "\"") : ""));
        }

        /// <summary>
        /// Direct → chain, giving the layout of config\guard.example.yaml: the jump
        /// nodes go before the residential exit and a dead node after it, a select
        /// group with them is added first in proxy-groups, the exit gets a
        /// dialer-proxy to that group, and the residential route rules go through it.
        /// </summary>
        public void SwitchToChain(IList<JumpNode> nodes)
        {
            RequireOk();
            if (Chain) throw new InvalidOperationException(L.T("已经是链式代理了", "It is Chained already"));
            if (nodes == null || nodes.Count == 0) throw new InvalidOperationException(L.T("至少要一个跳板节点", "At least one jump node is needed"));
            foreach (YamlItem x in _exits)
                if (x.Flow || KeyLineIndex(x, "dialer-proxy") == x.Start)
                    throw new InvalidOperationException(L.T("住宅节点「", "The residential node \"") + x.Name + L.T("」的写法认不出来，这种配置请在 Clash Verge 里手动改", "\" is written in a way ClashGuard does not know; change a profile like this in Clash Verge by hand"));
            if (_groups.Count == 0) throw new InvalidOperationException(L.T("配置里没有 proxy-groups", "The profile has no proxy-groups"));

            // Chinese names when the deploy used them (跳板 / 死节点), template names otherwise.
            bool cn = Regex.IsMatch(ExitGroup + ExitName, @"[^\x00-\x7F]");
            var used = new HashSet<string>(AllNames(), StringComparer.OrdinalIgnoreCase);
            foreach (string r in new[] { "DIRECT", "REJECT", "REJECT-DROP", "PASS", "COMPATIBLE", "GLOBAL" }) used.Add(r);
            string group = UniqueName(cn ? "跳板" : "Jump", used);
            string dead = UniqueName(cn ? "死节点" : "Dead", used);
            foreach (JumpNode n in nodes)
            {
                string b = Regex.Replace(n.Name ?? "", @"\s+", " ").Trim();
                if (b.Length > 40) b = b.Substring(0, 40).Trim();
                n.Name = UniqueName(b.Length > 0 ? b : "跳板", used);
            }

            int gi = _groups[0].Indent;
            string gpad = new string(' ', gi), gpad2 = new string(' ', gi + 2);
            List<YamlItem> byPos = _exits.OrderBy(x => x.Start).ToList();
            YamlItem firstExit = byPos[0], lastExit = byPos[byPos.Count - 1];

            Mutate(() =>
            {
                foreach (RouteEntry r in Routes) RetargetRule(r.Line, group);

                // Inserted lines by position; several at one position keep their order.
                var inserts = new SortedDictionary<int, List<string>>();
                Action<int, IEnumerable<string>> add = (at, ls) =>
                {
                    List<string> l;
                    if (!inserts.TryGetValue(at, out l)) inserts[at] = l = new List<string>();
                    l.AddRange(ls);
                };

                var groupBlock = new List<string> { gpad + "- name: " + Yaml.Q(group), gpad2 + "type: select", gpad2 + "proxies:" };
                foreach (JumpNode n in nodes) groupBlock.Add(gpad2 + "  - " + Yaml.Q(n.Name));
                groupBlock.Add(gpad2 + "  - " + Yaml.Q(dead));
                add(_groups[0].Start, groupBlock);

                // Jumps go before the first residential, the dead node after the last one (as in the template).
                string pad = new string(' ', firstExit.Indent);
                var jumps = new List<string>();
                foreach (JumpNode n in nodes)
                    jumps.AddRange(n.ToYaml().TrimEnd('\n').Split('\n').Select(l => pad + l.Substring(2)));
                add(firstExit.Start, jumps);

                foreach (YamlItem x in byPos)
                {
                    string dialerLine = new string(' ', KeyCol(x)) + "dialer-proxy: " + Yaml.Q(group);
                    int dl = KeyLineIndex(x, "dialer-proxy");
                    if (dl > 0) _lines[dl] = dialerLine;
                    else add(x.ContentEnd, new[] { dialerLine });
                }
                string lpad = new string(' ', lastExit.Indent), lpad2 = new string(' ', KeyCol(lastExit));
                add(lastExit.ContentEnd, new[]
                {
                    lpad + "- name: " + Yaml.Q(dead), lpad2 + "type: socks5", lpad2 + "server: 127.0.0.1", lpad2 + "port: 1", lpad2 + "udp: false",
                });

                // Bottom-up, so earlier positions stay valid.
                foreach (var ins in inserts.Reverse()) _lines.InsertRange(ins.Key, ins.Value);
                Analyze();
                if (Problem != null || !Chain || JumpGroup != group || JumpProblem != null)
                    throw new InvalidOperationException(L.T("改成链式代理失败：", "Switching to Chained failed: ") + (Problem ?? JumpProblem ?? L.T("跳板组没对上", "the jump group does not match")));
            });
            Changes.Add(L.T("改成链式代理（本机 → 跳板 → 住宅），跳板「", "Switch to Chained (PC → jump → residential), jumps \"") + string.Join(L.T("」「", "\", \""), nodes.Select(n => n.Name)) + L.T("」（", "\" (") +
                        string.Join(L.T("；", "; "), nodes.Select(n => n.Summary)) + L.T("）", ")"));
        }

        /// <summary>Strings the regenerated Clash Verge runtime config must contain once this profile is live.</summary>
        public List<string> Needles()
        {
            var n = new List<string>();
            foreach (ExitEntry x in Exits) { n.Add(x.Name); n.Add(x.Host); }
            n.AddRange(Jumps.Where(j => !j.Dead).Select(j => j.Name));
            n.AddRange(Routes.Select(r => r.Host));
            return n;
        }

        // ------------------------------------------------------------ edit helpers

        void RequireOk()
        {
            if (Problem != null) throw new InvalidOperationException(Problem);
        }

        void RequireJumps()
        {
            RequireOk();
            if (!Chain) throw new InvalidOperationException(L.T("当前是只用住宅（本机直接连住宅），没有跳板", "It is Residential only now (this PC connects to the residential directly), with no jump"));
            if (JumpProblem != null) throw new InvalidOperationException(JumpProblem);
        }

        IEnumerable<string> AllNames()
        {
            return _proxies.Select(p => p.Name).Concat(_groups.Select(g => g.Name)).Where(s => s.Length > 0);
        }

        /// <summary>Runs an edit on the lines; on any exception puts every line back and re-analyzes.</summary>
        void Mutate(Action edit)
        {
            var saved = new List<string>(_lines);
            int changes = Changes.Count;
            try { edit(); }
            catch
            {
                _lines.Clear();
                _lines.AddRange(saved);
                if (Changes.Count > changes) Changes.RemoveRange(changes, Changes.Count - changes);
                Analyze();
                throw;
            }
        }

        /// <summary>The column of the keys of a block-style item ("  - name: x" → 4).</summary>
        int KeyCol(YamlItem it)
        {
            string first = _lines[it.Start];
            int ki = it.Indent + 1;
            while (ki < first.Length && first[ki] == ' ') ki++;
            return ki;
        }

        /// <summary>A residential SOCKS5 node named <paramref name="name"/>, indented and routed like <paramref name="like"/>.</summary>
        List<string> ExitBlock(YamlItem like, string name, Residential r)
        {
            string pad = new string(' ', like.Indent), pad2 = new string(' ', KeyCol(like));
            var block = new List<string>
            {
                pad + "- name: " + Yaml.Q(name),
                pad2 + "type: socks5",
                pad2 + "server: " + Yaml.Q(r.Host),
                pad2 + "port: " + r.Port.ToString(CultureInfo.InvariantCulture),
            };
            if (r.Username.Length > 0)
            {
                block.Add(pad2 + "username: " + Yaml.Q(r.Username));
                block.Add(pad2 + "password: " + Yaml.Q(r.Password));
            }
            block.Add(pad2 + "udp: " + (like.Get("udp") == "true" ? "true" : "false"));
            if (like.Get("dialer-proxy").Length > 0) block.Add(pad2 + "dialer-proxy: " + Yaml.Q(like.Get("dialer-proxy")));
            return block;
        }

        static bool SameServer(YamlItem p, Residential r)
        {
            return string.Equals(p.Get("server"), r.Host, StringComparison.OrdinalIgnoreCase) && p.Port == r.Port && p.Get("username") == r.Username;
        }

        /// <summary>The dialer-proxy of a node, with "DIRECT" (the same as none) as "".</summary>
        static string DialerOf(YamlItem p)
        {
            string d = p.Get("dialer-proxy");
            return string.Equals(d, "DIRECT", StringComparison.OrdinalIgnoreCase) ? "" : d;
        }

        static string UniqueName(string name, HashSet<string> used)
        {
            string n = name;
            for (int k = 2; used.Contains(n); k++) n = name + "-" + k;
            used.Add(n);
            return n;
        }

        /// <summary>The line of a top-level key of a block-style item, or -1.</summary>
        int KeyLineIndex(YamlItem it, string key)
        {
            var re = new Regex(@"^(-\s+)?[""']?" + Regex.Escape(key) + @"[""']?\s*:");
            int ki = -1;
            for (int i = it.Start; i < it.ContentEnd; i++)
            {
                string l = _lines[i];
                if (Blank(l)) continue;
                int ind = IndentOf(l);
                if (i == it.Start)
                {
                    ki = it.Indent + 1;
                    while (ki < l.Length && l[ki] == ' ') ki++;
                    if (re.IsMatch(l.Substring(ind))) return i;
                    continue;
                }
                if (ind == ki && re.IsMatch(l.Substring(ind))) return i;
            }
            return -1;
        }

        /// <summary>True when a name is used anywhere but as a member of <paramref name="except"/>.</summary>
        bool UsedElsewhere(string name, YamlItem except)
        {
            if (_groups.Any(g => g != except && (g.Name == name || g.Members.Contains(name)))) return true;
            if (_proxies.Any(p => p.Get("dialer-proxy") == name)) return true;
            if (_rules.Any(r => RuleTarget(r) == name)) return true;
            return UsedOutsideSections(name);
        }

        /// <summary>DNS "url#proxy" or a rule-provider "proxy: name" outside proxies / groups / rules.</summary>
        bool UsedOutsideSections(string name)
        {
            int pk = FindTop("proxies"), gk = FindTop("proxy-groups");
            var skip = new List<KeyValuePair<int, int>>
            {
                new KeyValuePair<int, int>(pk, SectionEnd(pk)),
                new KeyValuePair<int, int>(gk, SectionEnd(gk)),
                new KeyValuePair<int, int>(_rulesKey, SectionEnd(_rulesKey)),
            };
            string n = Regex.Escape(name);
            var hash = new Regex("#" + n + @"[""']?\s*(#.*)?$");
            var proxy = new Regex(@"^\s*(-\s+)?[""']?proxy[""']?\s*:\s*[""']?" + n + @"[""']?\s*(#.*)?$");
            for (int i = 0; i < _lines.Count; i++)
            {
                if (skip.Any(s => i >= s.Key && i < s.Value)) continue;
                string l = _lines[i];
                if (l.TrimStart().StartsWith("#", StringComparison.Ordinal)) continue;
                if (hash.IsMatch(l) || proxy.IsMatch(l)) return true;
            }
            return false;
        }

        /// <summary>Rewrites the target (third field) of a "- TYPE,value,target[,opts]" rule line.</summary>
        void RetargetRule(int line, string target)
        {
            string l = _lines[line];
            string prefix = Regex.Match(l, @"^\s*-\s*").Value;
            string[] parts = Scalar(l.Substring(prefix.Length)).Split(',');
            if (parts.Length < 3) throw new InvalidOperationException(L.T("规则格式认不出来：", "Unknown rule format: ") + l.Trim());
            parts[2] = target;
            string rule = string.Join(",", parts);
            if (rule.Contains("#") || rule.Contains(": ")) rule = Yaml.Q(rule);
            _lines[line] = prefix + rule;
        }

        YamlItem Proxy(string name) { return _proxies.FirstOrDefault(p => p.Name == name); }
        YamlItem Group(string name) { return _groups.FirstOrDefault(g => g.Name == name); }

        int JumpInsertPoint()
        {
            YamlItem last = null;
            foreach (YamlItem p in _proxies)
                if (Jumps.Any(j => j.Name == p.Name && !j.Dead)) last = p;
            if (last != null) return last.ContentEnd;
            return _res.Start;
        }

        /// <summary>Adds a member to a group, before member index <paramref name="before"/> (or last when -1).</summary>
        void AddMember(YamlItem g, string name, int before)
        {
            if (g.MembersFlowLine >= 0)
            {
                var list = new List<string>(g.Members);
                if (before >= 0) list.Insert(before, name); else list.Add(name);
                RewriteFlowMembers(g.MembersFlowLine, list);
                return;
            }
            if (g.MemberLines.Count == 0) throw new InvalidOperationException(L.T("组「", "The group \"") + g.Name + L.T("」没有节点列表", "\" has no node list"));
            string prefix = Regex.Match(_lines[g.MemberLines[0]], @"^\s*-\s*").Value;
            int at = before >= 0 ? g.MemberLines[before] : g.MemberLines[g.MemberLines.Count - 1] + 1;
            _lines.Insert(at, prefix + Yaml.Q(name));
        }

        void RewriteFlowMembers(int line, List<string> members)
        {
            string l = _lines[line];
            Match m = Regex.Match(l, @"(^|[\s{,])proxies\s*:\s*\[");
            if (!m.Success) throw new InvalidOperationException(L.T("节点列表格式认不出来", "Unknown node list format"));
            int open = m.Index + m.Length - 1;
            int close = MatchingBracket(l, open);
            if (close < 0) throw new InvalidOperationException(L.T("节点列表格式认不出来", "Unknown node list format"));
            _lines[line] = l.Substring(0, open) + "[" + string.Join(", ", members.Select(Yaml.Q)) + "]" + l.Substring(close + 1);
        }

        void InsertRoute(string host)
        {
            string rule = IsIPv4(host)
                ? "IP-CIDR," + host + "/32," + RouteTarget + ",no-resolve"
                : "DOMAIN," + host + "," + RouteTarget;
            if (rule.Contains("#") || rule.Contains(": ")) rule = Yaml.Q(rule);
            string prefix = _ruleLines.Count > 0 ? Regex.Match(_lines[_ruleLines[0]], @"^\s*-\s*").Value : "  - ";
            int at = Routes.Count > 0 ? Routes.Max(r => r.Line) + 1 : (_ruleLines.Count > 0 ? _ruleLines[0] : _rulesKey + 1);
            _lines.Insert(at, prefix + rule);
        }

        static string RuleTarget(string rule)
        {
            string[] parts = rule.Split(',');
            string kind = parts[0].Trim().ToUpperInvariant();
            if (kind == "AND" || kind == "OR" || kind == "NOT" || kind == "SUB-RULE") return null;
            if (kind == "MATCH") return parts.Length > 1 ? parts[1].Trim() : null;
            return parts.Length > 2 ? parts[2].Trim() : null;
        }

        static bool SameHost(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        public static bool IsIPv4(string s)
        {
            IPAddress a;
            return Regex.IsMatch(s ?? "", @"^\d{1,3}(\.\d{1,3}){3}$") && IPAddress.TryParse(s, out a);
        }

        /// <summary>The server address out of "host", "host:port", "host:port:user:pass" or "socks5://...".</summary>
        public static string RouteHost(string input)
        {
            string s = (input ?? "").Trim();
            if (s.Length == 0) throw new InvalidOperationException(L.T("是空的", "It is empty"));
            string host;
            if (s.Contains(":") || s.Contains("@"))
            {
                try { host = LinkParser.ParseResidential(s).Host; }
                catch (FormatException e) { throw new InvalidOperationException(e.Message); }
            }
            else host = s;
            host = host.Trim().TrimEnd('.').ToLowerInvariant();
            if (IsIPv4(host))
            {
                byte[] b = IPAddress.Parse(host).GetAddressBytes();
                bool lan = b[0] == 0 || b[0] == 10 || b[0] == 127 || (b[0] == 169 && b[1] == 254) ||
                           (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) ||
                           (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || b[0] >= 224;
                if (lan) throw new InvalidOperationException(host + L.T(" 是内网或保留地址，不是住宅服务器", " is a private or reserved address, not a residential server"));
                return host;
            }
            if (!Regex.IsMatch(host, @"^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$"))
                throw new InvalidOperationException(L.T("地址不对：要 IPv4 地址或域名", "Wrong address: it needs an IPv4 address or a domain name"));
            return host;
        }

        // ------------------------------------------------------------ parsing

        void Analyze()
        {
            Problem = null; JumpProblem = null; Chain = false; JumpOnlyOption = false; UdpGuardMissing = false;
            ExitGroup = JumpGroup = RouteTarget = ExitName = ExitHost = ExitUser = null;
            ExitPort = 0;
            Jumps.Clear(); Routes.Clear(); Exits.Clear(); _ruleLines.Clear(); _rules.Clear();
            LegacyJumpExits.Clear(); ExitMembers.Clear();
            _res = null;
            _exits = new List<YamlItem>();
            _proxies = _groups = null;

            int pk = FindTop("proxies"), gk = FindTop("proxy-groups");
            _rulesKey = FindTop("rules");
            if (pk < 0 || gk < 0 || _rulesKey < 0)
            {
                Problem = L.T("配置里找不到 proxies / proxy-groups / rules 这三段（或者写成了单行格式）", "The profile lacks the proxies / proxy-groups / rules sections (or they are written on one line)");
                return;
            }
            _proxies = Items(pk, SectionEnd(pk), false);
            _groups = Items(gk, SectionEnd(gk), true);
            if (_proxies == null || _groups == null)
            {
                _proxies = _proxies ?? new List<YamlItem>();
                _groups = _groups ?? new List<YamlItem>();
                Problem = L.T("proxies / proxy-groups 的缩进格式认不出来", "Unknown indentation in proxies / proxy-groups");
                return;
            }
            int re = SectionEnd(_rulesKey);
            for (int i = _rulesKey + 1; i < re; i++)
            {
                string l = _lines[i];
                if (Blank(l)) continue;
                int ind = IndentOf(l);
                if (!IsDash(l, ind)) { Problem = L.T("rules 段的格式认不出来", "Unknown format in the rules section"); return; }
                _ruleLines.Add(i);
                _rules.Add(Scalar(l.Substring(ind + 1)));
            }
            if (_rules.Count == 0) { Problem = L.T("rules 段是空的", "The rules section is empty"); return; }
            UdpGuardMissing = !_rules.Any(IsUdpReject);

            Match mm = Regex.Match(_rules[_rules.Count - 1], @"^MATCH\s*,\s*(.+?)\s*$");
            if (!mm.Success) { Problem = L.T("最后一条规则不是 MATCH，不是 ClashGuard 的配置结构", "The last rule is not MATCH, so this is not ClashGuard's profile layout"); return; }
            ExitGroup = mm.Groups[1].Value;
            YamlItem eg = Group(ExitGroup);
            if (eg == null || eg.Members.Count == 0)
            {
                Problem = L.T("海外出口组「", "The overseas exit group \"") + ExitGroup + L.T("」里没有住宅节点，不是 ClashGuard 的配置结构", "\" has no residential node, so this is not ClashGuard's profile layout");
                return;
            }
            if (eg.Members.Distinct().Count() != eg.Members.Count)
            {
                Problem = L.T("海外出口组「", "The overseas exit group \"") + ExitGroup + L.T("」里有重复的节点", "\" has a duplicate node");
                return;
            }
            // Members: residential SOCKS5 nodes, and optionally the group the residentials dial
            // through (「只用跳板」: 本机 → 跳板 → 网站). Jump nodes of that group listed one by one
            // are the legacy form of the same.
            string jumpGroupName = null;
            var jumpMembers = new HashSet<string>(StringComparer.Ordinal);
            foreach (string m in eg.Members)
            {
                YamlItem p = Proxy(m);
                string d = p != null && string.Equals(p.Get("type"), "socks5", StringComparison.OrdinalIgnoreCase) ? DialerOf(p) : "";
                YamlItem dg = d.Length > 0 ? Group(d) : null;
                if (dg != null) { jumpGroupName = d; jumpMembers.UnionWith(dg.Members); break; }
            }
            // Deployed with 「只用跳板」 and no residential yet: no SOCKS5 member at all, and the jump
            // group is the member that holds ClashGuard's dead node (acceptance test 9 switches to
            // it). Any other group there (a subscription's node picker) is not ours.
            if (jumpGroupName == null && !eg.Members.Any(m => IsSocks(Proxy(m))))
            {
                foreach (string m in eg.Members)
                {
                    YamlItem g = Proxy(m) == null ? Group(m) : null;
                    if (g == null || !g.Members.Any(x => { YamlItem p = Proxy(x); return p != null && IsDeadNode(p); })) continue;
                    jumpGroupName = m;
                    jumpMembers.UnionWith(g.Members);
                    break;
                }
            }
            var exits = new List<YamlItem>();
            foreach (string m in eg.Members)
            {
                ExitMembers.Add(m);
                if (m == jumpGroupName) { JumpOnlyOption = true; continue; }
                YamlItem p = Proxy(m);
                if (p != null && jumpMembers.Contains(m) && !IsDeadNode(p))
                {
                    LegacyJumpExits.Add(m);
                    continue;
                }
                if (p == null || !string.Equals(p.Get("type"), "socks5", StringComparison.OrdinalIgnoreCase))
                {
                    Problem = L.T("海外出口组里的「", "The overseas exit group's \"") + m + L.T("」不是 SOCKS5 住宅节点，也不是跳板组（海外出口组只能放住宅和跳板组，不能放 DIRECT、别的组或其他节点）", "\" is neither a SOCKS5 residential node nor the jump group (the overseas exit group may hold only residentials and the jump group, not DIRECT, other groups or other nodes)");
                    return;
                }
                exits.Add(p);
            }
            // No residential is fine only with 「只用跳板」 (本机 → 跳板 → 网站).
            if (exits.Count == 0 && !JumpOnlyOption)
            {
                Problem = L.T("海外出口组「", "The overseas exit group \"") + ExitGroup + L.T("」里没有住宅节点，不是 ClashGuard 的配置结构", "\" has no residential node, so this is not ClashGuard's profile layout");
                return;
            }
            // Several exits: only a select group, so the IP never changes by itself.
            if (eg.Members.Count > 1 && !string.Equals(eg.Get("type"), "select", StringComparison.OrdinalIgnoreCase))
            {
                Problem = L.T("海外出口组「", "The overseas exit group \"") + ExitGroup + L.T("」是 ", "\" is of type ") + eg.Get("type") + L.T(" 类型，会自己在几个住宅之间换 IP；请在 Clash Verge 里改成 select（手动选）", ", which switches IP among its residentials by itself; change it to select (manual) in Clash Verge");
                return;
            }
            List<string> dialers = exits.Count > 0 ? exits.Select(DialerOf).Distinct().ToList() : new List<string> { jumpGroupName };
            if (dialers.Count > 1)
            {
                Problem = L.T("几个住宅出口的连法不一样（", "The residential exits connect in different ways (") + string.Join(L.T("、", ", "), dialers.Select(d => d.Length == 0 ? L.T("不经过跳板", "not through a jump") : L.T("经过「", "through \"") + d + L.T("」", "\""))) +
                          L.T("），这种配置请在 Clash Verge 里手动改", "); change a profile like this in Clash Verge by hand");
                return;
            }
            _exits = exits;
            _res = exits.Count > 0 ? exits[0] : null;
            foreach (YamlItem p in exits)
                Exits.Add(new ExitEntry { Name = p.Name, Host = p.Get("server"), Port = p.Port, User = p.Get("username") });
            if (_res != null)
            {
                ExitName = _res.Name;
                ExitHost = _res.Get("server");
                ExitPort = _res.Port;
                ExitUser = _res.Get("username");
            }
            string dialer = dialers[0];
            Chain = dialer.Length > 0;
            RouteTarget = Chain ? dialer : "DIRECT";

            if (Chain)
            {
                YamlItem jg = Group(dialer);
                if (jg == null) JumpProblem = L.T("住宅的 dialer-proxy 指向单个节点「", "The residential's dialer-proxy points at the single node \"") + dialer + L.T("」而不是一个组，这里没法加减跳板", "\" rather than a group, so jumps cannot be added or removed here");
                else
                {
                    JumpGroup = dialer;
                    foreach (string m in jg.Members)
                    {
                        YamlItem p = Proxy(m);
                        var e = new JumpEntry { Name = m, IsProxy = p != null };
                        if (p != null) { e.Type = p.Get("type"); e.Server = p.Get("server"); e.Port = p.Port; }
                        e.Dead = (p != null && IsDeadNode(p)) || m == "Dead" || m == "死节点";
                        Jumps.Add(e);
                    }
                }
            }

            for (int i = 0; i < _rules.Count; i++)
            {
                string[] parts = _rules[i].Split(',');
                if (parts.Length < 3 || parts[2].Trim() != RouteTarget) continue;
                string kind = parts[0].Trim().ToUpperInvariant(), val = parts[1].Trim();
                string host = null;
                if (kind == "IP-CIDR" && val.EndsWith("/32", StringComparison.Ordinal)) host = val.Substring(0, val.Length - 3);
                else if (kind == "DOMAIN") host = val;
                if (host == null) continue;
                Routes.Add(new RouteEntry { Line = _ruleLines[i], Host = host, IsExit = Exits.Any(x => SameHost(host, x.Host)) });
            }
        }

        static bool IsSocks(YamlItem p)
        {
            return p != null && string.Equals(p.Get("type"), "socks5", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsDeadNode(YamlItem p)
        {
            return (p.Get("server") == "127.0.0.1" && p.Port == 1) || p.Name == "Dead" || p.Name == "死节点";
        }

        static int IndentOf(string l)
        {
            int i = 0;
            while (i < l.Length && l[i] == ' ') i++;
            return i;
        }

        static bool Blank(string l)
        {
            string t = l.Trim();
            return t.Length == 0 || t.StartsWith("#", StringComparison.Ordinal);
        }

        static bool IsDash(string l, int ind)
        {
            return ind < l.Length && l[ind] == '-' && (ind + 1 == l.Length || l[ind + 1] == ' ');
        }

        int FindTop(string key)
        {
            var re = new Regex("^" + Regex.Escape(key) + @":\s*(#.*)?$");
            for (int i = 0; i < _lines.Count; i++) if (re.IsMatch(_lines[i])) return i;
            return -1;
        }

        int SectionEnd(int key)
        {
            for (int i = key + 1; i < _lines.Count; i++)
            {
                string l = _lines[i];
                if (l.Length > 0 && l[0] != ' ' && l[0] != '#' && l[0] != '-') return i;
            }
            return _lines.Count;
        }

        List<YamlItem> Items(int key, int end, bool groups)
        {
            var items = new List<YamlItem>();
            int indent = -1;
            for (int i = key + 1; i < end; i++)
            {
                string l = _lines[i];
                if (Blank(l)) continue;
                if (l.Contains("\t")) return null;
                int ind = IndentOf(l);
                bool dash = IsDash(l, ind);
                if (indent < 0)
                {
                    if (!dash) return null;
                    indent = ind;
                }
                if (ind < indent || (ind == indent && !dash)) return null;
                if (dash && ind == indent)
                {
                    if (items.Count > 0) items[items.Count - 1].End = i;
                    items.Add(new YamlItem { Start = i, Indent = ind });
                }
            }
            if (items.Count > 0) items[items.Count - 1].End = end;
            foreach (YamlItem it in items)
            {
                it.ContentEnd = it.Start + 1;
                for (int i = it.Start + 1; i < it.End; i++) if (!Blank(_lines[i])) it.ContentEnd = i + 1;
                ParseItem(it, groups);
            }
            return items;
        }

        void ParseItem(YamlItem it, bool groups)
        {
            string first = _lines[it.Start];
            int ci = it.Indent + 1;
            while (ci < first.Length && first[ci] == ' ') ci++;
            string rest = first.Substring(ci);
            if (rest.StartsWith("{", StringComparison.Ordinal))
            {
                it.Flow = true;
                int close = MatchingBracket(rest, 0);
                if (close < 0) return;
                foreach (string part in SplitFlow(rest.Substring(1, close - 1)))
                {
                    Match m = Regex.Match(part, @"^([^:\s]+)\s*:\s*(.*)$", RegexOptions.Singleline);
                    if (!m.Success) continue;
                    string k = Scalar(m.Groups[1].Value), v = m.Groups[2].Value.Trim();
                    if (groups && k == "proxies" && v.StartsWith("[", StringComparison.Ordinal))
                    {
                        it.MembersFlowLine = it.Start;
                        it.Members.AddRange(FlowList(v));
                    }
                    else it.Keys[k] = Scalar(v);
                }
                return;
            }
            int from = it.Start;
            if (rest.Trim().Length == 0)
            {
                // "-" alone on its line, keys below it.
                from = -1;
                for (int i = it.Start + 1; i < it.ContentEnd; i++)
                {
                    if (Blank(_lines[i])) continue;
                    ci = IndentOf(_lines[i]);
                    from = i;
                    break;
                }
                if (from < 0) return;
            }
            else KeyLine(it, rest, it.Start, ci, groups);
            for (int i = from == it.Start ? it.Start + 1 : from; i < it.ContentEnd; i++)
            {
                string l = _lines[i];
                if (Blank(l)) continue;
                if (IndentOf(l) == ci && !IsDash(l, ci)) KeyLine(it, l.Substring(ci), i, ci, groups);
            }
        }

        void KeyLine(YamlItem it, string s, int line, int ci, bool groups)
        {
            Match m = Regex.Match(s, @"^(""[^""]*""|'[^']*'|[^\s:#""'][^:#]*?)\s*:(?:\s+(.*))?$");
            if (!m.Success) return;
            string key = Scalar(m.Groups[1].Value);
            string raw = m.Groups[2].Value;
            if (groups && key == "proxies")
            {
                string v = raw.Trim();
                if (v.StartsWith("[", StringComparison.Ordinal))
                {
                    it.MembersFlowLine = line;
                    it.Members.AddRange(FlowList(v));
                    return;
                }
                for (int j = line + 1; j < it.ContentEnd; j++)
                {
                    string l = _lines[j];
                    if (Blank(l)) continue;
                    int ind = IndentOf(l);
                    if (!IsDash(l, ind) || ind < ci) break;
                    it.Members.Add(Scalar(l.Substring(ind + 1)));
                    it.MemberLines.Add(j);
                }
                return;
            }
            it.Keys[key] = Scalar(raw);
        }

        static List<string> FlowList(string v)
        {
            int close = MatchingBracket(v, 0);
            if (close < 0) return new List<string>();
            return SplitFlow(v.Substring(1, close - 1)).Select(Scalar).Where(s => s.Length > 0).ToList();
        }

        static int MatchingBracket(string s, int open)
        {
            int depth = 0;
            char q = '\0';
            for (int i = open; i < s.Length; i++)
            {
                char c = s[i];
                if (q != '\0')
                {
                    if (q == '"' && c == '\\') { i++; continue; }
                    if (c == q) q = '\0';
                    continue;
                }
                if (c == '"' || c == '\'') { q = c; continue; }
                if (c == '[' || c == '{') depth++;
                else if (c == ']' || c == '}')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        static List<string> SplitFlow(string inner)
        {
            var parts = new List<string>();
            var sb = new StringBuilder();
            int depth = 0;
            char q = '\0';
            for (int i = 0; i < inner.Length; i++)
            {
                char c = inner[i];
                if (q != '\0')
                {
                    sb.Append(c);
                    if (q == '"' && c == '\\' && i + 1 < inner.Length) { sb.Append(inner[++i]); continue; }
                    if (c == q) q = '\0';
                    continue;
                }
                if (c == '"' || c == '\'') { q = c; sb.Append(c); continue; }
                if (c == '[' || c == '{') depth++;
                if (c == ']' || c == '}') depth--;
                if (c == ',' && depth == 0) { parts.Add(sb.ToString().Trim()); sb.Clear(); continue; }
                sb.Append(c);
            }
            if (sb.ToString().Trim().Length > 0) parts.Add(sb.ToString().Trim());
            return parts;
        }

        /// <summary>A YAML scalar as text: unquotes "..." / '...', drops a trailing " # comment".</summary>
        public static string Scalar(string raw)
        {
            string v = (raw ?? "").Trim();
            if (v.StartsWith("\"", StringComparison.Ordinal))
            {
                var sb = new StringBuilder();
                for (int i = 1; i < v.Length; i++)
                {
                    char c = v[i];
                    if (c == '"') return sb.ToString();
                    if (c != '\\' || i + 1 >= v.Length) { sb.Append(c); continue; }
                    char n = v[++i];
                    int hex = n == 'x' ? 2 : n == 'u' ? 4 : 0;
                    if (hex > 0 && i + hex < v.Length)
                    {
                        int code;
                        if (int.TryParse(v.Substring(i + 1, hex), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                        {
                            sb.Append((char)code);
                            i += hex;
                            continue;
                        }
                    }
                    sb.Append(n == 'n' ? '\n' : n == 't' ? '\t' : n);
                }
                return sb.ToString();
            }
            if (v.StartsWith("'", StringComparison.Ordinal))
            {
                var sb = new StringBuilder();
                for (int i = 1; i < v.Length; i++)
                {
                    if (v[i] != '\'') { sb.Append(v[i]); continue; }
                    if (i + 1 < v.Length && v[i + 1] == '\'') { sb.Append('\''); i++; continue; }
                    return sb.ToString();
                }
                return sb.ToString();
            }
            int h = v.IndexOf(" #", StringComparison.Ordinal);
            if (h >= 0) v = v.Substring(0, h);
            return v.Trim();
        }

        // ------------------------------------------------------------ locating the profile

        /// <summary>The profile Clash Verge is using (profiles.yaml "current"), or null with a reason.</summary>
        public static string CurrentProfilePath(out string error)
        {
            error = null;
            string py = Path.Combine(Paths.VergeDataDir, "profiles.yaml");
            if (!File.Exists(py)) { error = L.T("没找到 Clash Verge 的配置列表（profiles.yaml）。先用部署向导装好配置。", "Clash Verge's profile list (profiles.yaml) was not found. Install the profile with the setup wizard first."); return null; }
            string current = null, uid = null, file = null, type = null, foundFile = null, foundType = null;
            bool found = false;
            var keys = new HashSet<string>();
            foreach (string raw in File.ReadAllLines(py, Encoding.UTF8).Concat(new[] { "- uid: " }))
            {
                Match m;
                // Clash Verge cannot read a file with a top-level key twice (ClashGuard up to 0.8.0 wrote a
                // second "items:" into a fresh install's file) and then runs with no profile at all.
                if ((m = Regex.Match(raw, @"^([^\s#-][^:]*):")).Success && !keys.Add(m.Groups[1].Value))
                {
                    error = L.T("Clash Verge 的配置列表（profiles.yaml）已损坏：「", "Clash Verge's profile list (profiles.yaml) is broken: \"") + m.Groups[1].Value +
                            L.T("」出现了两次，Clash Verge 读不出它，所以没有加载任何配置。请在部署向导中重新写入配置。", "\" appears twice, so Clash Verge cannot read it and runs with no profile. Write the profile again in the setup wizard.");
                    return null;
                }
                if ((m = Regex.Match(raw, @"^current:\s*(.*)$")).Success) { current = Scalar(m.Groups[1].Value); continue; }
                if ((m = Regex.Match(raw, @"^\s*-\s*uid:\s*(.*)$")).Success)
                {
                    if (!found && uid != null && uid == current) { found = true; foundFile = file; foundType = type; }
                    uid = Scalar(m.Groups[1].Value); file = null; type = null;
                    continue;
                }
                if ((m = Regex.Match(raw, @"^\s+file:\s*(.*)$")).Success) file = Scalar(m.Groups[1].Value);
                else if ((m = Regex.Match(raw, @"^\s+type:\s*(.*)$")).Success) type = Scalar(m.Groups[1].Value);
            }
            if (string.IsNullOrEmpty(current)) { error = L.T("Clash Verge 里没有选中的配置。先用部署向导装好配置。", "No profile is selected in Clash Verge. Install the profile with the setup wizard first."); return null; }
            if (!found || string.IsNullOrEmpty(foundFile)) { error = L.T("在 profiles.yaml 里找不到当前配置「", "The current profile \"") + current + L.T("」。", "\" is not in profiles.yaml."); return null; }
            if (foundType != "local")
            {
                error = L.T("Clash Verge 当前用的是订阅配置「", "Clash Verge uses the subscription profile \"") + current + L.T("」，更新订阅时会把改动覆盖掉。这里只改本地配置（部署向导装的那个）。", "\" now, and a subscription update would overwrite changes. Only the local profile (the one the setup wizard installed) can be changed here.");
                return null;
            }
            string path = Path.Combine(Paths.VergeDataDir, "profiles", foundFile);
            if (!File.Exists(path)) { error = L.T("配置文件不见了：", "The profile file is gone: ") + foundFile; return null; }
            return path;
        }
    }
}
