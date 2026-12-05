using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ClashGuard
{
    /// <summary>A jump node as Mihomo proxy fields, ready to be written into the profile.</summary>
    sealed class JumpNode
    {
        public string Name = "";
        public string Protocol = "";
        public string Host = "";
        public int Port;
        /// <summary>Ordered key/value pairs; values are already YAML (quoted or nested).</summary>
        public readonly List<KeyValuePair<string, string>> Fields = new List<KeyValuePair<string, string>>();

        public void Add(string key, string yamlValue) { Fields.Add(new KeyValuePair<string, string>(key, yamlValue)); }

        /// <summary>A field's value as text (unquoted), or null when the node has no such field.</summary>
        public string Field(string key)
        {
            foreach (KeyValuePair<string, string> f in Fields)
                if (f.Key == key) return ProfileEditor.Scalar(f.Value);
            return null;
        }

        public string Summary { get { return Protocol + " · " + Host + ":" + Port; } }

        public string ToYaml()
        {
            var sb = new StringBuilder();
            sb.Append("  - name: ").Append(Yaml.Q(Name)).Append('\n');
            sb.Append("    type: ").Append(Protocol).Append('\n');
            sb.Append("    server: ").Append(Yaml.Q(Host)).Append('\n');
            sb.Append("    port: ").Append(Port.ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach (KeyValuePair<string, string> f in Fields)
            {
                if (f.Value.StartsWith("\n")) sb.Append("    ").Append(f.Key).Append(':').Append(f.Value.Replace("\n", "\n      ")).Append('\n');
                else sb.Append("    ").Append(f.Key).Append(": ").Append(f.Value).Append('\n');
            }
            return sb.ToString();
        }
    }

    sealed class Residential
    {
        public string Host = "";
        public int Port;
        public string Username = "";
        public string Password = "";
        public bool HostIsIp { get { IPAddress a; return IPAddress.TryParse(Host, out a) && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork; } }
        public string Summary { get { return "SOCKS5 · " + Host + ":" + Port + (Username.Length > 0 ? L.T(" · 账号 ", " · user ") + Username : L.T(" · 无账号", " · no user")); } }
    }

    static class Yaml
    {
        /// <summary>Double-quoted YAML scalar.</summary>
        public static string Q(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c < 0x20) sb.Append("\\x").Append(((int)c).ToString("x2"));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }
    }

    /// <summary>
    /// Parses share links (hysteria2/hy2, vless, trojan, ss, vmess) and residential
    /// SOCKS5 strings. Errors are thrown as FormatException with a Chinese message.
    /// </summary>
    static class LinkParser
    {
        public static JumpNode ParseJump(string link)
        {
            link = (link ?? "").Trim();
            if (link.Length == 0) throw new FormatException(L.T("是空的", "it is empty"));
            int sep = link.IndexOf("://", StringComparison.Ordinal);
            if (sep <= 0) throw new FormatException(L.T("不是分享链接（应以 hysteria2:// 、vless:// 等开头）", "not a share link (it should start with hysteria2://, vless:// or the like)"));
            string scheme = link.Substring(0, sep).ToLowerInvariant();
            switch (scheme)
            {
                case "hysteria2":
                case "hy2": return Hysteria2(link.Substring(sep + 3));
                case "vless": return Vless(link.Substring(sep + 3));
                case "trojan": return Trojan(link.Substring(sep + 3));
                case "ss": return Shadowsocks(link.Substring(sep + 3));
                case "vmess": return Vmess(link.Substring(sep + 3));
                default:
                    throw new FormatException(L.T("暂不支持 ", "not supported yet: ") + scheme + L.T("://（支持 hysteria2、vless、trojan、ss、vmess）。其他协议的节点请在 Clash Verge 里自己添加", ":// (supported: hysteria2, vless, trojan, ss, vmess). Add nodes of other protocols in Clash Verge yourself"));
            }
        }

        // ------------------------------------------------------------ generic URI pieces

        sealed class Parts
        {
            public string User = "";
            public string Host = "";
            public string PortText = "";
            public int Port;
            public string Name = "";
            public Dictionary<string, string> Query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string Q(string key) { string v; return Query.TryGetValue(key, out v) ? v : ""; }
            public bool Flag(string key) { string v = Q(key).ToLowerInvariant(); return v == "1" || v == "true"; }
        }

        static Parts Split(string rest, bool needUser)
        {
            var p = new Parts();
            int hash = rest.IndexOf('#');
            if (hash >= 0)
            {
                p.Name = Unescape(rest.Substring(hash + 1)).Trim();
                rest = rest.Substring(0, hash);
            }
            int q = rest.IndexOf('?');
            if (q >= 0)
            {
                foreach (string kv in rest.Substring(q + 1).Split('&'))
                {
                    if (kv.Length == 0) continue;
                    int eq = kv.IndexOf('=');
                    string k = eq < 0 ? kv : kv.Substring(0, eq);
                    string v = eq < 0 ? "" : kv.Substring(eq + 1);
                    p.Query[Unescape(k)] = Unescape(v);
                }
                rest = rest.Substring(0, q);
            }
            rest = rest.TrimEnd('/');
            int at = rest.LastIndexOf('@');
            if (at >= 0)
            {
                p.User = Unescape(rest.Substring(0, at));
                rest = rest.Substring(at + 1);
            }
            else if (needUser) throw new FormatException(L.T("链接里缺少密码 / UUID（@ 前面那一段）", "the link has no password / UUID (the part before @)"));

            if (rest.StartsWith("["))
            {
                int close = rest.IndexOf(']');
                if (close < 0) throw new FormatException(L.T("服务器地址格式不对", "the server address is malformed"));
                p.Host = rest.Substring(1, close - 1);
                p.PortText = rest.Substring(close + 1).TrimStart(':');
            }
            else
            {
                int colon = rest.LastIndexOf(':');
                if (colon < 0) { p.Host = rest; p.PortText = ""; }
                else { p.Host = rest.Substring(0, colon); p.PortText = rest.Substring(colon + 1); }
            }
            p.Host = p.Host.Trim();
            if (p.Host.Length == 0) throw new FormatException(L.T("缺少服务器地址", "the server address is missing"));
            if (!Regex.IsMatch(p.Host, @"^[A-Za-z0-9.\-:_]+$")) throw new FormatException(L.T("服务器地址里有不认识的字符", "the server address has characters that are not allowed"));
            Match m = Regex.Match(p.PortText, @"^\d+");
            if (m.Success) p.Port = int.Parse(m.Value, CultureInfo.InvariantCulture);
            return p;
        }

        static string Unescape(string s)
        {
            try { return Uri.UnescapeDataString(s); } catch { return s; }
        }

        static void RequirePort(Parts p, int fallback)
        {
            if (p.Port == 0) p.Port = fallback;
            if (p.Port <= 0 || p.Port > 65535) throw new FormatException(L.T("端口不对：", "wrong port: ") + p.PortText);
        }

        static bool IsIp(string host)
        {
            IPAddress a;
            return IPAddress.TryParse(host, out a);
        }

        static void Transport(JumpNode n, string network, Parts p)
        {
            switch (network)
            {
                case "":
                case "tcp":
                    if (p.Q("headerType") == "http") throw new FormatException(L.T("暂不支持 tcp+http 伪装", "tcp+http obfuscation is not supported yet"));
                    n.Add("network", "tcp");
                    break;
                case "ws":
                {
                    n.Add("network", "ws");
                    string opts = "\npath: " + Yaml.Q(p.Q("path").Length > 0 ? p.Q("path") : "/");
                    if (p.Q("host").Length > 0) opts += "\nheaders:\n  Host: " + Yaml.Q(p.Q("host"));
                    n.Add("ws-opts", opts);
                    break;
                }
                case "grpc":
                    n.Add("network", "grpc");
                    n.Add("grpc-opts", "\ngrpc-service-name: " + Yaml.Q(p.Q("serviceName")));
                    break;
                default:
                    throw new FormatException(L.T("暂不支持传输方式 ", "not supported yet: transport ") + network + L.T("（支持 tcp、ws、grpc）", " (supported: tcp, ws, grpc)"));
            }
        }

        // ------------------------------------------------------------ protocols

        static JumpNode Hysteria2(string rest)
        {
            Parts p = Split(rest, true);
            var n = new JumpNode { Protocol = "hysteria2", Host = p.Host, Name = p.Name };
            // Port hopping: "443,20000-50000" in the authority or ?mport=
            string ports = p.Q("mport");
            if (ports.Length == 0 && Regex.IsMatch(p.PortText, @"[,\-]")) ports = p.PortText;
            RequirePort(p, 443);
            n.Port = p.Port;
            if (ports.Length > 0) n.Add("ports", Yaml.Q(ports));
            if (p.User.Length == 0) throw new FormatException(L.T("缺少密码", "the password is missing"));
            n.Add("password", Yaml.Q(p.User));
            string sni = p.Q("sni").Length > 0 ? p.Q("sni") : p.Q("peer");
            if (sni.Length == 0 && !IsIp(p.Host)) sni = p.Host;
            if (sni.Length > 0) n.Add("sni", Yaml.Q(sni));
            n.Add("skip-cert-verify", p.Flag("insecure") || p.Flag("allowInsecure") ? "true" : "false");
            string obfs = p.Q("obfs");
            if (obfs.Length > 0 && obfs != "none")
            {
                n.Add("obfs", Yaml.Q(obfs));
                n.Add("obfs-password", Yaml.Q(p.Q("obfs-password")));
            }
            if (p.Q("pinSHA256").Length > 0) n.Add("fingerprint", Yaml.Q(p.Q("pinSHA256")));
            return n;
        }

        static JumpNode Vless(string rest)
        {
            Parts p = Split(rest, true);
            RequirePort(p, 443);
            var n = new JumpNode { Protocol = "vless", Host = p.Host, Port = p.Port, Name = p.Name };
            if (!Regex.IsMatch(p.User, @"^[0-9a-fA-F\-]{32,36}$")) throw new FormatException(L.T("UUID 格式不对", "the UUID is malformed"));
            n.Add("uuid", Yaml.Q(p.User));
            n.Add("udp", "true");
            Transport(n, p.Q("type").ToLowerInvariant(), p);
            string security = p.Q("security").ToLowerInvariant();
            string sni = p.Q("sni").Length > 0 ? p.Q("sni") : p.Q("peer");
            if (security == "tls" || security == "reality")
            {
                n.Add("tls", "true");
                if (sni.Length > 0) n.Add("servername", Yaml.Q(sni));
                string fp = p.Q("fp").Length > 0 ? p.Q("fp") : (security == "reality" ? "chrome" : "");
                if (fp.Length > 0) n.Add("client-fingerprint", Yaml.Q(fp));
                if (p.Flag("allowInsecure") || p.Flag("insecure")) n.Add("skip-cert-verify", "true");
                if (security == "reality")
                {
                    if (p.Q("pbk").Length == 0) throw new FormatException(L.T("REALITY 链接缺少 pbk（公钥）", "the REALITY link has no pbk (public key)"));
                    n.Add("reality-opts", "\npublic-key: " + Yaml.Q(p.Q("pbk")) + "\nshort-id: " + Yaml.Q(p.Q("sid")));
                }
            }
            else if (security.Length > 0 && security != "none")
            {
                throw new FormatException(L.T("暂不支持 security=", "not supported yet: security=") + security);
            }
            if (p.Q("flow").Length > 0) n.Add("flow", Yaml.Q(p.Q("flow")));
            return n;
        }

        static JumpNode Trojan(string rest)
        {
            Parts p = Split(rest, true);
            RequirePort(p, 443);
            var n = new JumpNode { Protocol = "trojan", Host = p.Host, Port = p.Port, Name = p.Name };
            if (p.User.Length == 0) throw new FormatException(L.T("缺少密码", "the password is missing"));
            n.Add("password", Yaml.Q(p.User));
            n.Add("udp", "true");
            string sni = p.Q("sni").Length > 0 ? p.Q("sni") : p.Q("peer");
            if (sni.Length > 0) n.Add("sni", Yaml.Q(sni));
            if (p.Q("fp").Length > 0) n.Add("client-fingerprint", Yaml.Q(p.Q("fp")));
            n.Add("skip-cert-verify", p.Flag("allowInsecure") || p.Flag("insecure") ? "true" : "false");
            string type = p.Q("type").ToLowerInvariant();
            if (type.Length > 0 && type != "tcp") Transport(n, type, p);
            return n;
        }

        static JumpNode Shadowsocks(string rest)
        {
            string name = "";
            int hash = rest.IndexOf('#');
            if (hash >= 0) { name = Unescape(rest.Substring(hash + 1)).Trim(); rest = rest.Substring(0, hash); }
            if (rest.IndexOf('@') < 0)
            {
                // Legacy form: ss://base64(method:password@host:port)
                string q0 = "";
                int qi = rest.IndexOf('?');
                if (qi >= 0) { q0 = rest.Substring(qi); rest = rest.Substring(0, qi); }
                rest = Base64(rest.TrimEnd('/')) + q0;
            }
            Parts p = Split(rest + (name.Length > 0 ? "#" + Uri.EscapeDataString(name) : ""), true);
            RequirePort(p, 0);
            if (p.Q("plugin").Length > 0) throw new FormatException(L.T("暂不支持带插件（plugin）的 ss 节点", "ss nodes with a plugin are not supported yet"));
            string user = p.User;
            if (user.IndexOf(':') < 0) user = Base64(user);
            int colon = user.IndexOf(':');
            if (colon <= 0) throw new FormatException(L.T("ss 链接里的加密方式/密码格式不对", "the cipher/password part of the ss link is malformed"));
            var n = new JumpNode { Protocol = "ss", Host = p.Host, Port = p.Port, Name = p.Name };
            n.Add("cipher", Yaml.Q(user.Substring(0, colon)));
            n.Add("password", Yaml.Q(user.Substring(colon + 1)));
            n.Add("udp", "true");
            return n;
        }

        static JumpNode Vmess(string rest)
        {
            int hash = rest.IndexOf('#');
            if (hash >= 0) rest = rest.Substring(0, hash);
            Dictionary<string, object> j;
            try
            {
                j = new JavaScriptSerializer().DeserializeObject(Base64(rest.Trim())) as Dictionary<string, object>;
            }
            catch (Exception e) { throw new FormatException(L.T("vmess 链接解不开：", "the vmess link cannot be decoded: ") + e.Message); }
            if (j == null) throw new FormatException(L.T("vmess 链接内容不是 JSON", "the vmess link does not hold JSON"));
            Func<string, string> g = k =>
            {
                object v;
                return j.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture).Trim() : "";
            };
            int port;
            if (!int.TryParse(g("port"), out port) || port <= 0 || port > 65535) throw new FormatException(L.T("端口不对", "wrong port"));
            string host = g("add");
            if (host.Length == 0 || !Regex.IsMatch(host, @"^[A-Za-z0-9.\-:_]+$")) throw new FormatException(L.T("服务器地址不对", "wrong server address"));
            var n = new JumpNode { Protocol = "vmess", Host = host, Port = port, Name = g("ps") };
            if (!Regex.IsMatch(g("id"), @"^[0-9a-fA-F\-]{32,36}$")) throw new FormatException(L.T("UUID 格式不对", "the UUID is malformed"));
            n.Add("uuid", Yaml.Q(g("id")));
            int aid;
            n.Add("alterId", (int.TryParse(g("aid"), out aid) ? aid : 0).ToString(CultureInfo.InvariantCulture));
            n.Add("cipher", Yaml.Q(g("scy").Length > 0 ? g("scy") : "auto"));
            n.Add("udp", "true");
            var p = new Parts();
            p.Query["path"] = g("path");
            p.Query["host"] = g("host");
            p.Query["serviceName"] = g("path");
            p.Query["headerType"] = g("type");
            Transport(n, g("net").ToLowerInvariant(), p);
            if (g("tls") == "tls")
            {
                n.Add("tls", "true");
                string sni = g("sni").Length > 0 ? g("sni") : g("host");
                if (sni.Length > 0) n.Add("servername", Yaml.Q(sni));
                if (g("fp").Length > 0) n.Add("client-fingerprint", Yaml.Q(g("fp")));
            }
            return n;
        }

        /// <summary>user:pass when <paramref name="s"/> is that in Base64 (v2rayN's socks links), else null.</summary>
        static string Base64UserInfo(string s)
        {
            string d;
            try { d = Base64(Uri.UnescapeDataString(s)); }
            catch (FormatException) { return null; }
            return d.IndexOf(':') > 0 && d.All(c => c >= 0x20 && c < 0x7f) ? d : null;
        }

        static string Base64(string s)
        {
            s = s.Trim().Replace('-', '+').Replace('_', '/');
            switch (s.Length % 4)
            {
                case 2: s += "=="; break;
                case 3: s += "="; break;
            }
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); }
            catch { throw new FormatException(L.T("Base64 内容解不开", "the Base64 content cannot be decoded")); }
        }

        // ------------------------------------------------------------ residential

        /// <summary>
        /// host:port:user:pass, socks5://user:pass@host:port, user:pass@host:port or host:port; also
        /// v2rayN's share links: socks://&lt;Base64 of user:pass&gt;@host:port#remark, or the whole
        /// user:pass@host:port in Base64.
        /// </summary>
        public static Residential ParseResidential(string text)
        {
            string s = (text ?? "").Trim();
            if (s.Length == 0) throw new FormatException(L.T("是空的", "it is empty"));
            var r = new Residential();
            int sep = s.IndexOf("://", StringComparison.Ordinal);
            if (sep >= 0)
            {
                string scheme = s.Substring(0, sep).ToLowerInvariant();
                if (scheme != "socks5" && scheme != "socks" && scheme != "socks5h")
                    throw new FormatException(L.T("住宅要是 SOCKS5（", "the residential must be SOCKS5 (") + scheme + L.T(":// 不行）", ":// will not do)"));
                s = s.Substring(sep + 3);
                // A share link's remark and query say nothing the profile needs.
                int hash = s.IndexOf('#');
                if (hash >= 0) s = s.Substring(0, hash);
                int query = s.IndexOf('?');
                if (query >= 0) s = s.Substring(0, query);
                s = s.TrimEnd('/');
                if (s.IndexOf('@') < 0 && s.IndexOf(':') < 0) s = Base64(s).Trim();
            }
            string userinfo = null;
            bool decoded = false; // Base64 user:pass is taken as it is, not percent-decoded
            int at = s.LastIndexOf('@');
            if (at >= 0)
            {
                userinfo = s.Substring(0, at);
                s = s.Substring(at + 1);
                string plain = sep >= 0 && userinfo.IndexOf(':') < 0 ? Base64UserInfo(userinfo) : null;
                if (plain != null) { userinfo = plain; decoded = true; }
            }

            string[] parts = s.Split(new[] { ':' }, 4);
            if (parts.Length < 2) throw new FormatException(L.T("格式应为 host:port:用户名:密码", "the format is host:port:username:password"));
            r.Host = parts[0].Trim();
            int port;
            if (!int.TryParse(parts[1].Trim(), out port) || port <= 0 || port > 65535) throw new FormatException(L.T("端口不对：", "wrong port: ") + parts[1]);
            r.Port = port;
            if (userinfo != null)
            {
                if (parts.Length > 2) throw new FormatException(L.T("格式不对：@ 后面只能是 host:port", "wrong format: only host:port may follow @"));
                int c = userinfo.IndexOf(':');
                Func<string, string> un = x => decoded ? x : Unescape(x);
                r.Username = un(c < 0 ? userinfo : userinfo.Substring(0, c));
                r.Password = c < 0 ? "" : un(userinfo.Substring(c + 1));
            }
            else if (parts.Length == 3) throw new FormatException(L.T("有用户名没密码：格式应为 host:port:用户名:密码", "a username without a password: the format is host:port:username:password"));
            else if (parts.Length == 4)
            {
                r.Username = parts[2];
                r.Password = parts[3];
            }
            if (r.Host.Length == 0 || !Regex.IsMatch(r.Host, @"^[A-Za-z0-9.\-_]+$")) throw new FormatException(L.T("服务器地址不对", "wrong server address"));
            return r;
        }
    }
}
