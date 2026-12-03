using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;

namespace WfpProto
{
    enum TunMatch { Address, Luid }

    sealed class WfpException : Exception
    {
        public readonly uint Code;
        public WfpException(string what, uint code) : base(what + "失败（" + Native.Hex(code) + Explain(code) + "）") { Code = code; }

        static string Explain(uint code)
        {
            switch (code)
            {
                case Native.E_ACCESSDENIED: return "，拒绝访问：要用管理员身份运行";
                case Native.FWP_E_ALREADY_EXISTS: return "，已存在：可能还有一个原型窗口开着，先关掉它";
                case 0x80320005: return "，找不到这一层";
                case 0x80320004: return "，找不到这个条件字段";
                case 0x80320025: return "，这一层不支持这个条件";
                default: return "";
            }
        }
    }

    /// <summary>One condition of a filter. Conditions on the same field are OR'd, on different fields AND'd.</summary>
    sealed class Cond
    {
        public Guid Field;
        public uint Type;
        public ulong Inline;   // FWP_UINT8 / 16 / 32
        public ulong U64;      // FWP_UINT64 (passed by pointer)
        public uint Addr, Mask; // FWP_V4_ADDR_MASK
        public IntPtr Blob;    // FWP_BYTE_BLOB_TYPE (an app id from FwpmGetAppIdFromFileName0)

        public static Cond UInt8(Guid field, byte v) { return new Cond { Field = field, Type = Native.FWP_UINT8, Inline = v }; }
        public static Cond UInt16(Guid field, ushort v) { return new Cond { Field = field, Type = Native.FWP_UINT16, Inline = v }; }
        public static Cond UInt32(Guid field, uint v) { return new Cond { Field = field, Type = Native.FWP_UINT32, Inline = v }; }
        public static Cond UInt64(Guid field, ulong v) { return new Cond { Field = field, Type = Native.FWP_UINT64, U64 = v }; }
        public static Cond AppId(IntPtr blob) { return new Cond { Field = Native.CONDITION_ALE_APP_ID, Type = Native.FWP_BYTE_BLOB_TYPE, Blob = blob }; }
        public static Cond RemoteV4(uint addr, uint mask) { return new Cond { Field = Native.CONDITION_IP_REMOTE_ADDRESS, Type = Native.FWP_V4_ADDR_MASK, Addr = addr, Mask = mask }; }
        public static Cond LocalV4(IPAddress a) { return UInt32(Native.CONDITION_IP_LOCAL_ADDRESS, Net.HostOrder(a)); }

        public Native.FWP_VALUE0 ToValue(Mem m)
        {
            var v = new Native.FWP_VALUE0 { type = Type };
            switch (Type)
            {
                case Native.FWP_UINT8:
                case Native.FWP_UINT16:
                case Native.FWP_UINT32: v.value = new IntPtr(unchecked((long)Inline)); break;
                case Native.FWP_UINT64: v.value = m.UInt64(U64); break;
                case Native.FWP_BYTE_BLOB_TYPE: v.value = Blob; break;
                case Native.FWP_V4_ADDR_MASK: v.value = m.Struct(new Native.FWP_V4_ADDR_AND_MASK { addr = Addr, mask = Mask }); break;
                default: throw new InvalidOperationException("不支持的条件类型 " + Type);
            }
            return v;
        }
    }

    sealed class Rule
    {
        public string Name;      // what it does, shown in the summary
        public string LayerName; // which layer this copy sits in
        public Guid Layer;
        public byte Weight;      // 0-15 inside our sublayer: the highest matching weight decides
        public bool Permit;
        public readonly List<Cond> Conds = new List<Cond>();
    }

    sealed class Plan
    {
        public List<string> CorePaths = new List<string>();
        public TunMatch Tun;
        public IPAddress TunV4;
        public ulong TunLuid;
        /// <summary>Set for the self-check: every filter also requires this program, so nothing else on the machine is touched.</summary>
        public string SafeSelf;
    }

    /// <summary>The kill switch as WFP filters, in one sublayer of the highest weight.</summary>
    static class RuleSet
    {
        static readonly Guid[] All = { Native.LAYER_ALE_AUTH_CONNECT_V4, Native.LAYER_ALE_AUTH_CONNECT_V6, Native.LAYER_ALE_AUTH_RECV_ACCEPT_V4, Native.LAYER_ALE_AUTH_RECV_ACCEPT_V6 };
        static readonly Guid[] V4 = { Native.LAYER_ALE_AUTH_CONNECT_V4, Native.LAYER_ALE_AUTH_RECV_ACCEPT_V4 };
        static readonly Guid[] V6 = { Native.LAYER_ALE_AUTH_CONNECT_V6, Native.LAYER_ALE_AUTH_RECV_ACCEPT_V6 };
        static readonly Guid[] Out = { Native.LAYER_ALE_AUTH_CONNECT_V4, Native.LAYER_ALE_AUTH_CONNECT_V6 };

        // Same ranges as the ClashGuard LAN firewall rule.
        static readonly uint[][] Lan =
        {
            new uint[] { 0x0A000000, 0xFF000000 }, // 10.0.0.0/8
            new uint[] { 0xAC100000, 0xFFF00000 }, // 172.16.0.0/12
            new uint[] { 0xC0A80000, 0xFFFF0000 }, // 192.168.0.0/16
            new uint[] { 0xA9FE0000, 0xFFFF0000 }, // 169.254.0.0/16
            new uint[] { 0x64400000, 0xFFC00000 }, // 100.64.0.0/10
        };

        public static List<Rule> Build(Plan p, WfpSession s)
        {
            var rules = new List<Rule>();
            Cond self = p.SafeSelf != null ? Cond.AppId(s.AppId(p.SafeSelf)) : null;

            // 15: the Clash core and its service may go anywhere (they reach the nodes over the real network).
            // Left out of the self-check, where it would have nothing to do.
            if (self == null && p.CorePaths.Count > 0)
                Add(rules, "放行 Clash 内核和服务", All, 15, true, p.CorePaths.Select(path => Cond.AppId(s.AppId(path))), null);

            Add(rules, "放行本机回环", All, 14, true, new[] { Cond.UInt32(Native.CONDITION_INTERFACE_TYPE, Native.IF_TYPE_SOFTWARE_LOOPBACK) }, self);

            if (p.Tun == TunMatch.Address)
                Add(rules, "放行 TUN（按地址 " + p.TunV4 + "）", V4, 13, true, new[] { Cond.LocalV4(p.TunV4) }, self);
            else
                Add(rules, "放行 TUN（按 LUID " + p.TunLuid.ToString("X") + "）", All, 13, true, new[] { Cond.UInt64(Native.CONDITION_IP_LOCAL_INTERFACE, p.TunLuid) }, self);

            Add(rules, "放行 DHCP", V4, 12, true, new[]
            {
                Cond.UInt8(Native.CONDITION_IP_PROTOCOL, Native.IPPROTO_UDP),
                Cond.UInt16(Native.CONDITION_IP_LOCAL_PORT, 68),
                Cond.UInt16(Native.CONDITION_IP_REMOTE_PORT, 67),
            }, self);
            Add(rules, "放行 DHCPv6", V6, 12, true, new[]
            {
                Cond.UInt8(Native.CONDITION_IP_PROTOCOL, Native.IPPROTO_UDP),
                Cond.UInt16(Native.CONDITION_IP_LOCAL_PORT, 546),
                Cond.UInt16(Native.CONDITION_IP_REMOTE_PORT, 547),
            }, self);

            // 11: DNS that does not go through the TUN (to the router, say) is blocked, so the
            // ISP does not see the names while the proxy is down. Above the LAN permit.
            Add(rules, "拦截不经 TUN 的 DNS（53、853 端口）", Out, 11, false, new[]
            {
                Cond.UInt16(Native.CONDITION_IP_REMOTE_PORT, 53),
                Cond.UInt16(Native.CONDITION_IP_REMOTE_PORT, 853),
            }, self);

            Add(rules, "放行局域网", V4, 10, true, Lan.Select(r => Cond.RemoteV4(r[0], r[1])), self);

            Add(rules, "拦截其余全部", All, 0, false, new Cond[0], self);
            return rules;
        }

        static void Add(List<Rule> rules, string name, Guid[] layers, byte weight, bool permit, IEnumerable<Cond> conds, Cond self)
        {
            List<Cond> list = conds.ToList();
            foreach (Guid layer in layers)
            {
                var r = new Rule { Name = name, LayerName = LayerName(layer), Layer = layer, Weight = weight, Permit = permit };
                r.Conds.AddRange(list);
                if (self != null) r.Conds.Add(self);
                rules.Add(r);
            }
        }

        public static string LayerName(Guid layer)
        {
            if (layer == Native.LAYER_ALE_AUTH_CONNECT_V4) return "出站 IPv4";
            if (layer == Native.LAYER_ALE_AUTH_CONNECT_V6) return "出站 IPv6";
            if (layer == Native.LAYER_ALE_AUTH_RECV_ACCEPT_V4) return "入站 IPv4";
            if (layer == Native.LAYER_ALE_AUTH_RECV_ACCEPT_V6) return "入站 IPv6";
            return layer.ToString();
        }
    }

    /// <summary>
    /// A dynamic WFP session: the provider, sublayer and filters added through it are deleted by
    /// the Base Filtering Engine when the session closes, including when the process dies.
    /// </summary>
    sealed class WfpSession : IDisposable
    {
        public static readonly Guid ProviderKey = new Guid("e0def08c-191b-4380-bb3e-7c52915f1b48");
        public static readonly Guid SubLayerKey = new Guid("74ecfd1f-bef2-4222-80eb-e45f97faabb8");

        IntPtr _engine;
        readonly List<IntPtr> _appIds = new List<IntPtr>();
        readonly object _lock = new object();

        public int FilterCount { get; private set; }
        public bool IsOpen { get { return _engine != IntPtr.Zero; } }

        public static WfpSession OpenDynamic()
        {
            using (var m = new Mem())
            {
                var session = new Native.FWPM_SESSION0
                {
                    displayData = m.Display("ClashGuard WFP 原型", "临时会话：程序退出时规则自动删除"),
                    flags = Native.FWPM_SESSION_FLAG_DYNAMIC,
                    txnWaitTimeoutInMSec = Native.INFINITE,
                };
                IntPtr h;
                uint r = Native.FwpmEngineOpen0(IntPtr.Zero, Native.RPC_C_AUTHN_WINNT, IntPtr.Zero, ref session, out h);
                if (r != 0) throw new WfpException("打开 WFP 引擎", r);
                var s = new WfpSession();
                s._engine = h;
                return s;
            }
        }

        /// <summary>The WFP app id of a program file; freed with the session.</summary>
        public IntPtr AppId(string path)
        {
            IntPtr blob;
            uint r = Native.FwpmGetAppIdFromFileName0(path, out blob);
            if (r != 0) throw new WfpException("取得程序标识（" + path + "）", r);
            _appIds.Add(blob);
            return blob;
        }

        /// <summary>Adds the provider, the sublayer and every filter in one transaction: all of them or none.</summary>
        public void Add(List<Rule> rules)
        {
            using (var m = new Mem())
            {
                Check(Native.FwpmTransactionBegin0(_engine, 0), "开始事务");
                bool committed = false;
                try
                {
                    IntPtr providerKey = m.Struct(ProviderKey);
                    var provider = new Native.FWPM_PROVIDER0
                    {
                        providerKey = ProviderKey,
                        displayData = m.Display("ClashGuard WFP 原型", "ClashGuard 断网保护原型"),
                    };
                    Check(Native.FwpmProviderAdd0(_engine, ref provider, IntPtr.Zero), "添加提供者");

                    var sublayer = new Native.FWPM_SUBLAYER0
                    {
                        subLayerKey = SubLayerKey,
                        displayData = m.Display("ClashGuard WFP 原型", "断网保护规则"),
                        providerKey = providerKey,
                        weight = 0xFFFF,
                    };
                    Check(Native.FwpmSubLayerAdd0(_engine, ref sublayer, IntPtr.Zero), "添加子层");

                    int added = 0;
                    foreach (Rule rule in rules)
                    {
                        AddFilter(m, providerKey, rule);
                        added++;
                    }
                    Check(Native.FwpmTransactionCommit0(_engine), "提交事务");
                    committed = true;
                    FilterCount = added;
                }
                finally
                {
                    if (!committed) Native.FwpmTransactionAbort0(_engine);
                }
            }
        }

        void AddFilter(Mem m, IntPtr providerKey, Rule rule)
        {
            int n = rule.Conds.Count;
            int size = Marshal.SizeOf(typeof(Native.FWPM_FILTER_CONDITION0));
            IntPtr conds = n > 0 ? m.Alloc(size * n) : IntPtr.Zero;
            for (int i = 0; i < n; i++)
            {
                Cond c = rule.Conds[i];
                var fc = new Native.FWPM_FILTER_CONDITION0
                {
                    fieldKey = c.Field,
                    matchType = Native.FWP_MATCH_EQUAL,
                    conditionValue = c.ToValue(m),
                };
                Marshal.StructureToPtr(fc, IntPtr.Add(conds, i * size), false);
            }

            var filter = new Native.FWPM_FILTER0
            {
                displayData = m.Display("ClashGuard 原型：" + rule.Name + "（" + rule.LayerName + "）", null),
                providerKey = providerKey,
                layerKey = rule.Layer,
                subLayerKey = SubLayerKey,
                weight = new Native.FWP_VALUE0 { type = Native.FWP_UINT8, value = new IntPtr(rule.Weight) },
                numFilterConditions = (uint)n,
                filterCondition = conds,
                action = new Native.FWPM_ACTION0 { type = rule.Permit ? Native.FWP_ACTION_PERMIT : Native.FWP_ACTION_BLOCK },
            };
            ulong id;
            uint r = Native.FwpmFilterAdd0(_engine, ref filter, IntPtr.Zero, out id);
            if (r != 0) throw new WfpException("添加规则「" + rule.Name + "（" + rule.LayerName + "）」", r);
        }

        static void Check(uint r, string what)
        {
            if (r != 0) throw new WfpException(what, r);
        }

        /// <summary>Closes the session: the engine deletes every object added through it.</summary>
        public void Dispose()
        {
            lock (_lock)
            {
                if (_engine != IntPtr.Zero)
                {
                    Native.FwpmEngineClose0(_engine);
                    _engine = IntPtr.Zero;
                }
                foreach (IntPtr p in _appIds)
                {
                    IntPtr q = p;
                    Native.FwpmFreeMemory0(ref q);
                }
                _appIds.Clear();
            }
        }

        public sealed class ListResult
        {
            public uint OpenError, SubLayerError, EnumError;
            public bool SubLayerFound;
            public int Ours, Total;
        }

        /// <summary>Reads, from a separate ordinary session, whether the prototype's filters are in the engine.</summary>
        public static ListResult List()
        {
            var res = new ListResult();
            IntPtr engine;
            uint r = Native.FwpmEngineOpen0NoSession(IntPtr.Zero, Native.RPC_C_AUTHN_WINNT, IntPtr.Zero, IntPtr.Zero, out engine);
            if (r != 0) { res.OpenError = r; return res; }
            try
            {
                Guid key = SubLayerKey;
                IntPtr sublayer;
                r = Native.FwpmSubLayerGetByKey0(engine, ref key, out sublayer);
                if (r == 0)
                {
                    res.SubLayerFound = true;
                    Native.FwpmFreeMemory0(ref sublayer);
                }
                else res.SubLayerError = r;

                IntPtr handle;
                r = Native.FwpmFilterCreateEnumHandle0(engine, IntPtr.Zero, out handle);
                if (r != 0) { res.EnumError = r; return res; }
                try
                {
                    const uint batch = 256;
                    while (true)
                    {
                        IntPtr entries;
                        uint got;
                        r = Native.FwpmFilterEnum0(engine, handle, batch, out entries, out got);
                        if (r != 0) { res.EnumError = r; break; }
                        try
                        {
                            for (int i = 0; i < got; i++)
                            {
                                IntPtr fp = Marshal.ReadIntPtr(entries, i * IntPtr.Size);
                                var f = (Native.FWPM_FILTER0)Marshal.PtrToStructure(fp, typeof(Native.FWPM_FILTER0));
                                res.Total++;
                                if (f.subLayerKey == SubLayerKey) res.Ours++;
                            }
                        }
                        finally
                        {
                            if (entries != IntPtr.Zero) Native.FwpmFreeMemory0(ref entries);
                        }
                        if (got < batch) break;
                    }
                }
                finally { Native.FwpmFilterDestroyEnumHandle0(engine, handle); }
            }
            finally { Native.FwpmEngineClose0(engine); }
            return res;
        }
    }
}
