using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace ClashGuard
{
    /// <summary>What one STUN Binding request got back.</summary>
    sealed class StunReply
    {
        public string Server = "";
        public string Mapped = ""; // the address the server saw; "" when it did not answer
        public string Error = "";  // why there is no answer: 无响应, 被拒绝, ...
        public bool Ok { get { return Mapped.Length > 0; } }
    }

    /// <summary>
    /// UDP through the TUN the way a browser's WebRTC (and QUIC) goes: STUN servers in
    /// China (DIRECT by design: the control that shows UDP works at all) and abroad (must
    /// see the residential IP or nothing, never the real one).
    /// </summary>
    sealed class UdpState
    {
        public DateTime Time;
        public StunReply[] Domestic = new StunReply[0];
        public StunReply[] Overseas = new StunReply[0];
    }

    /// <summary>STUN (RFC 5389) Binding requests over UDP, the same as scripts\stun.ps1.</summary>
    static class Stun
    {
        public static readonly string[] DomesticServers = { "stun.miwifi.com:3478", "stun.qq.com:3478", "stun.chat.bilibili.com:3478" };
        public static readonly string[] OverseasServers = { "stun.l.google.com:19302", "stun.cloudflare.com:3478" };
        static readonly byte[] Cookie = { 0x21, 0x12, 0xA4, 0x42 };

        public static byte[] Request(byte[] txn)
        {
            var b = new byte[20];
            b[1] = 1; // Binding Request, no attributes
            Buffer.BlockCopy(Cookie, 0, b, 4, 4);
            Buffer.BlockCopy(txn, 0, b, 8, 12);
            return b;
        }

        /// <summary>
        /// The mapped address of a Binding Success Response to <paramref name="txn"/>, or null.
        /// XOR-MAPPED-ADDRESS wins over the plain MAPPED-ADDRESS.
        /// </summary>
        public static string Parse(byte[] d, int length, byte[] txn)
        {
            if (d == null || length < 20 || d[0] != 1 || d[1] != 1) return null;
            for (int i = 0; i < 4; i++) if (d[4 + i] != Cookie[i]) return null;
            for (int i = 0; i < 12; i++) if (d[8 + i] != txn[i]) return null;
            byte[] mask = Cookie.Concat(txn).ToArray();
            int end = Math.Min(length, 20 + (d[2] << 8 | d[3]));
            string plain = null;
            for (int p = 20; p + 4 <= end;)
            {
                int type = d[p] << 8 | d[p + 1], len = d[p + 2] << 8 | d[p + 3], v = p + 4;
                if (v + len > end) break;
                if ((type == 0x20 || type == 0x01) && len >= 8)
                {
                    int n = d[v + 1] == 1 ? 4 : d[v + 1] == 2 ? 16 : 0;
                    if (n > 0 && len >= 4 + n)
                    {
                        var ip = new byte[n];
                        for (int k = 0; k < n; k++) ip[k] = type == 0x20 ? (byte)(d[v + 4 + k] ^ mask[k]) : d[v + 4 + k];
                        string s = new IPAddress(ip).ToString();
                        if (type == 0x20) return s;
                        if (plain == null) plain = s;
                    }
                }
                p = v + ((len + 3) & ~3);
            }
            return plain;
        }

        /// <summary>One Binding request to "host:port", resolved by the system (a fake-ip under the TUN).</summary>
        public static StunReply Query(string server, int timeoutMs)
        {
            var r = new StunReply { Server = server };
            try
            {
                int colon = server.LastIndexOf(':');
                int port = int.Parse(server.Substring(colon + 1), CultureInfo.InvariantCulture);
                IPAddress ip = Dns.GetHostAddresses(server.Substring(0, colon)).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (ip == null) { r.Error = L.T("解析不到地址", "could not resolve the address"); return r; }
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.ReceiveTimeout = timeoutMs;
                    var txn = new byte[12];
                    using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(txn);
                    s.SendTo(Request(txn), new IPEndPoint(ip, port));
                    var buf = new byte[2048];
                    DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                    while (true)
                    {
                        int n = s.Receive(buf);
                        string m = Parse(buf, n, txn);
                        if (m != null) { r.Mapped = m; return r; }
                        if (DateTime.UtcNow >= deadline) { r.Error = L.T("无响应", "no response"); return r; }
                    }
                }
            }
            catch (SocketException e)
            {
                r.Error = e.SocketErrorCode == SocketError.TimedOut ? L.T("无响应", "no response") :
                          e.SocketErrorCode == SocketError.ConnectionReset ? L.T("被拒绝", "refused") : // ICMP port unreachable
                          e.SocketErrorCode == SocketError.HostNotFound || e.SocketErrorCode == SocketError.NoData ? L.T("域名解析失败", "DNS lookup failed") :
                          e.SocketErrorCode.ToString();
            }
            catch (Exception e) { r.Error = e.GetType().Name; }
            return r;
        }

        /// <summary>Every server at once; takes about <paramref name="timeoutMs"/> when some do not answer.</summary>
        public static UdpState Check(int timeoutMs = 2500)
        {
            Task<StunReply>[] dom = DomesticServers.Select(s => Task.Run(() => Query(s, timeoutMs))).ToArray();
            Task<StunReply>[] ovs = OverseasServers.Select(s => Task.Run(() => Query(s, timeoutMs))).ToArray();
            return new UdpState
            {
                Time = DateTime.Now,
                Domestic = dom.Select(t => t.Result).ToArray(),
                Overseas = ovs.Select(t => t.Result).ToArray(),
            };
        }

        /// <summary>
        /// ClashGuard.exe --stun-selftest: the parser against the sample responses of RFC 5769
        /// (2.2 IPv4, 2.3 IPv6; integrity and fingerprint left as zeros, the parser skips them).
        /// </summary>
        public static string SelfTest()
        {
            string head = "0101003c2112a442b7e7a701bc34d686fa87dfae" + "8022000b" + "7465737420766563746f7220"; // SOFTWARE "test vector"
            string tail = "00080014" + new string('0', 40) + "80280004" + "00000000";
            string v4 = Parse(Hex(head + "00200008" + "0001a147e112a643" + tail));
            string v6head = "01010048" + head.Substring(8);
            string v6 = Parse(Hex(v6head + "00200014" + "0002a1470113a9faa5d3f179bc25f4b5bed2b9d9" + tail));
            string wrongTxn = Parse(Hex(head + "00200008" + "0001a147e112a643" + tail), Hex("000000000000000000000000"));
            bool ok = v4 == "192.0.2.1" && v6 == "2001:db8:1234:5678:11:2233:4455:6677" && wrongTxn == null;
            return (ok ? "PASS" : "FAIL") + " v4=" + v4 + " v6=" + v6 + " wrongTxn=" + (wrongTxn ?? "null");
        }

        static string Parse(byte[] d) { return Parse(d, Hex("b7e7a701bc34d686fa87dfae")); }
        static string Parse(byte[] d, byte[] txn) { return Parse(d, d.Length, txn); }

        static byte[] Hex(string s)
        {
            var b = new byte[s.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(s.Substring(i * 2, 2), 16);
            return b;
        }
    }
}
