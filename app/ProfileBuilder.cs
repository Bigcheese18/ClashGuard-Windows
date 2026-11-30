using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ClashGuard
{
    /// <summary>
    /// Fills config\guard.example.yaml (chain) or guard.direct.example.yaml (direct)
    /// the same way AI_DEPLOY.md step 4 tells an agent to. Rules, DNS and TUN come
    /// from the template untouched; only proxies, the Jump group and the residential
    /// placeholders change.
    /// </summary>
    static class ProfileBuilder
    {
        static readonly string[] Reserved = { "Jump", "Dead", "Overseas", "ResidentialSOCKS5", "DIRECT", "REJECT", "GLOBAL" };

        public static string TemplatePath(bool chain)
        {
            if (Paths.RootDir == null) throw new InvalidOperationException("找不到 config 文件夹（请从完整的发布包运行）");
            return Path.Combine(Paths.RootDir, "config", chain ? "guard.example.yaml" : "guard.direct.example.yaml");
        }

        /// <summary>Gives every jump node a unique, non-reserved display name.</summary>
        public static void NameNodes(IList<JumpNode> nodes)
        {
            var used = new HashSet<string>(Reserved, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < nodes.Count; i++)
            {
                string n = Regex.Replace(nodes[i].Name ?? "", @"\s+", " ").Trim();
                if (n.Length == 0) n = "跳板" + (i + 1);
                if (n.Length > 40) n = n.Substring(0, 40).Trim();
                string candidate = n;
                int k = 2;
                while (used.Contains(candidate)) candidate = n + "-" + k++;
                used.Add(candidate);
                nodes[i].Name = candidate;
            }
        }

        public static string Build(bool chain, IList<JumpNode> jumps, Residential res)
        {
            string text = File.ReadAllText(TemplatePath(chain), Encoding.UTF8).Replace("\r\n", "\n");

            if (chain)
            {
                if (jumps == null || jumps.Count == 0) throw new ArgumentException("链式代理至少要一个跳板节点");
                NameNodes(jumps);
                const string head = "proxies:\n";
                const string residentialEntry = "  - name: \"ResidentialSOCKS5\"";
                int start = text.IndexOf(head, StringComparison.Ordinal);
                int end = text.IndexOf(residentialEntry, StringComparison.Ordinal);
                if (start < 0 || end < start) throw new InvalidOperationException("模板结构变了：找不到 proxies 段");
                start += head.Length;
                var nodes = new StringBuilder();
                foreach (JumpNode j in jumps) nodes.Append(j.ToYaml());
                text = text.Substring(0, start) + nodes + text.Substring(end);

                const string members = "      - \"<JUMP_NODE_1>\"\n      - \"<JUMP_NODE_2>\"\n";
                if (text.IndexOf(members, StringComparison.Ordinal) < 0) throw new InvalidOperationException("模板结构变了：找不到 Jump 组");
                var m = new StringBuilder();
                foreach (JumpNode j in jumps) m.Append("      - ").Append(Yaml.Q(j.Name)).Append('\n');
                text = text.Replace(members, m.ToString());
            }

            // Residential SOCKS5.
            text = text.Replace("server: \"<RESIDENTIAL_HOST>\"", "server: " + Yaml.Q(res.Host));
            text = text.Replace("port: <RESIDENTIAL_PORT>", "port: " + res.Port.ToString(CultureInfo.InvariantCulture));
            if (res.Username.Length > 0)
            {
                text = Regex.Replace(text, "(?m)^(\\s*)username: \"<RESIDENTIAL_USERNAME>\"$", "${1}username: " + Yaml.Q(res.Username).Replace("$", "$$"));
                text = Regex.Replace(text, "(?m)^(\\s*)password: \"<RESIDENTIAL_PASSWORD>\"$", "${1}password: " + Yaml.Q(res.Password).Replace("$", "$$"));
            }
            else
            {
                // IP-whitelisted residential: no auth lines at all.
                text = Regex.Replace(text, "(?m)^\\s*username: \"<RESIDENTIAL_USERNAME>\"\\n", "");
                text = Regex.Replace(text, "(?m)^\\s*password: \"<RESIDENTIAL_PASSWORD>\"\\n", "");
            }

            // Rule that sends the residential server itself via the jump (chain) or DIRECT (direct).
            Regex rule = new Regex(@"(?m)^(\s*- )IP-CIDR,<RESIDENTIAL_IP>/32,(\w+),no-resolve$");
            if (!rule.IsMatch(text)) throw new InvalidOperationException("模板结构变了：找不到住宅地址规则");
            text = rule.Replace(text, mm => res.HostIsIp
                ? mm.Groups[1].Value + "IP-CIDR," + res.Host + "/32," + mm.Groups[2].Value + ",no-resolve"
                : mm.Groups[1].Value + "DOMAIN," + res.Host + "," + mm.Groups[2].Value);

            // The template's comments describe placeholders; the generated file does not need them.
            var lines = text.Split('\n').Where(l => !l.TrimStart().StartsWith("#")).ToList();
            text = string.Join("\n", lines).Trim() + "\n";

            Match left = Regex.Match(text, @"<[A-Z0-9_]+>|<\.\.\.>");
            if (left.Success) throw new InvalidOperationException("模板里还有没替换的占位符：" + left.Value);
            if (chain != text.Contains("dialer-proxy: \"Jump\"")) throw new InvalidOperationException("生成结果和连接方式对不上（dialer-proxy）");

            return "# Generated by ClashGuard " + App.Version + " (" + (chain ? "chain" : "direct") + ") on " +
                   DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "\n" +
                   "# Contains your node and residential credentials. Do not share or commit this file.\n" + text;
        }
    }
}
