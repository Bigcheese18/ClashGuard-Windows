// ClashGuard kill switch on the Windows Filtering Platform (WFP).
//
// Every filter sits in ClashGuard's own sublayer at the highest weight (0xFFFF), which is
// judged before Windows Firewall's. A block here cannot be undone by a Windows Firewall
// Allow rule or by switching Windows Firewall off. Permits here are soft, so a block
// elsewhere (Windows Firewall, antivirus) still applies.
//
// The filters are persistent: they survive a reboot and a restart of the Base Filtering
// Engine (BFE). A boot-time copy of each filter is enforced from the moment TCP/IP starts
// until BFE takes over. Each filter has a fixed key derived from its slot name, so anyone can
// tell whether it is there, even without admin rights: the engine answers "access denied"
// for an object that exists and "not found" for one that does not.
//
// The code is C# 5 because Windows PowerShell 5.1 compiles this file with Add-Type. The
// scripts therefore need no separate exe, and off.ps1 works with nothing but this file. The
// tray app links the same file to read the state.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ClashGuardWfp
{
    public sealed class WfpException : Exception
    {
        public readonly uint Code;
        public WfpException(string what, uint code) : base(what + " failed (" + N.Hex(code) + N.Explain(code) + ")") { Code = code; }
    }

    /// <summary>The fwpuclnt.dll calls and structs, laid out as on 64-bit Windows.</summary>
    static class N
    {
        public const uint RPC_C_AUTHN_WINNT = 10;
        public const uint FWPM_SESSION_FLAG_DYNAMIC = 0x1;
        public const uint FWPM_SUBLAYER_FLAG_PERSISTENT = 0x1;
        public const uint FWPM_FILTER_FLAG_PERSISTENT = 0x1;
        public const uint FWPM_FILTER_FLAG_BOOTTIME = 0x2;
        public const uint FWPM_FILTER_FLAG_DISABLED = 0x20;

        public const uint FWP_ACTION_BLOCK = 0x1001;   // FWP_ACTION_FLAG_TERMINATING | 1
        public const uint FWP_ACTION_PERMIT = 0x1002;  // FWP_ACTION_FLAG_TERMINATING | 2

        public const uint FWP_UINT8 = 1;
        public const uint FWP_UINT16 = 2;
        public const uint FWP_UINT32 = 3;
        public const uint FWP_BYTE_BLOB_TYPE = 12;
        public const uint FWP_V4_ADDR_MASK = 0x100;
        public const uint FWP_MATCH_EQUAL = 0;

        public const uint IF_TYPE_SOFTWARE_LOOPBACK = 24;
        public const byte IPPROTO_UDP = 17;

        public const uint ERROR_ACCESS_DENIED = 0x5;
        public const uint E_ACCESSDENIED = 0x80070005;
        public const uint FWP_E_FILTER_NOT_FOUND = 0x80320003;
        public const uint FWP_E_SUBLAYER_NOT_FOUND = 0x80320007;

        public static readonly Guid LAYER_CONNECT_V4 = new Guid("c38d57d1-05a7-4c33-904f-7fbceee60e82");
        public static readonly Guid LAYER_CONNECT_V6 = new Guid("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
        public static readonly Guid LAYER_RECV_ACCEPT_V4 = new Guid("e1cd9fe7-f4b5-4273-96c0-592e487b8650");
        public static readonly Guid LAYER_RECV_ACCEPT_V6 = new Guid("a3b42c97-9f04-4672-b87e-cee9c483257f");

        public static readonly Guid CONDITION_ALE_APP_ID = new Guid("d78e1e87-8644-4ea5-9437-d809ecefc971");
        public static readonly Guid CONDITION_IP_LOCAL_ADDRESS = new Guid("d9ee00de-c1ef-4617-bfe3-ffd8f5a08957");
        public static readonly Guid CONDITION_IP_REMOTE_ADDRESS = new Guid("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
        public static readonly Guid CONDITION_IP_LOCAL_PORT = new Guid("0c1ba1af-5765-453f-af22-a8f791ac775b");
        public static readonly Guid CONDITION_IP_REMOTE_PORT = new Guid("c35a604d-d22b-4e1a-91b4-68f674ee674b");
        public static readonly Guid CONDITION_IP_PROTOCOL = new Guid("3971ef2b-623e-4f9a-8cb1-6e79b806b9a7");
        public static readonly Guid CONDITION_INTERFACE_TYPE = new Guid("daf8cd14-e09e-4c93-a5ae-c5c13b73ffca");

        [StructLayout(LayoutKind.Sequential)]
        public struct FWPM_DISPLAY_DATA0
        {
            public IntPtr name;
            public IntPtr description;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FWP_BYTE_BLOB
        {
            public uint size;
            public IntPtr data;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FWPM_SESSION0
        {
            public Guid sessionKey;
            public FWPM_DISPLAY_DATA0 displayData;
            public uint flags;
            public uint txnWaitTimeoutInMSec;
            public uint processId;
            public IntPtr sid;
            public IntPtr username;
            public int kernelMode;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FWPM_SUBLAYER0
        {
            public Guid subLayerKey;
            public FWPM_DISPLAY_DATA0 displayData;
            public uint flags;
            public IntPtr providerKey;
            public FWP_BYTE_BLOB providerData;
            public ushort weight;
        }

        /// <summary>FWP_VALUE0 / FWP_CONDITION_VALUE0: values up to 32 bits sit in the union, the rest are pointers.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct FWP_VALUE0
        {
            public uint type;
            public IntPtr value;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FWPM_FILTER_CONDITION0
        {
            public Guid fieldKey;
            public uint matchType;
            public FWP_VALUE0 conditionValue;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FWPM_ACTION0
        {
            public uint type;
            public Guid filterType;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FWPM_FILTER0
        {
            public Guid filterKey;
            public FWPM_DISPLAY_DATA0 displayData;
            public uint flags;
            public IntPtr providerKey;
            public FWP_BYTE_BLOB providerData;
            public Guid layerKey;
            public Guid subLayerKey;
            public FWP_VALUE0 weight;
            public uint numFilterConditions;
            public IntPtr filterCondition;
            public FWPM_ACTION0 action;
            // union { UINT64 rawContext; GUID providerContextKey; }: 16 bytes, 8-byte aligned.
            public ulong providerContext0;
            public ulong providerContext1;
            public IntPtr reserved;
            public ulong filterId;
            public FWP_VALUE0 effectiveWeight;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FWP_V4_ADDR_AND_MASK
        {
            public uint addr;   // host byte order
            public uint mask;
        }

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmEngineOpen0(IntPtr serverName, uint authnService, IntPtr authIdentity, ref FWPM_SESSION0 session, out IntPtr engineHandle);

        [DllImport("fwpuclnt.dll", EntryPoint = "FwpmEngineOpen0")]
        public static extern uint FwpmEngineOpen0NoSession(IntPtr serverName, uint authnService, IntPtr authIdentity, IntPtr session, out IntPtr engineHandle);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmEngineClose0(IntPtr engineHandle);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmTransactionBegin0(IntPtr engineHandle, uint flags);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmTransactionCommit0(IntPtr engineHandle);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmTransactionAbort0(IntPtr engineHandle);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmSubLayerAdd0(IntPtr engineHandle, ref FWPM_SUBLAYER0 subLayer, IntPtr sd);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmSubLayerGetByKey0(IntPtr engineHandle, ref Guid key, out IntPtr subLayer);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmSubLayerDeleteByKey0(IntPtr engineHandle, ref Guid key);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmFilterAdd0(IntPtr engineHandle, ref FWPM_FILTER0 filter, IntPtr sd, out ulong id);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmFilterGetByKey0(IntPtr engineHandle, ref Guid key, out IntPtr filter);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmFilterDeleteByKey0(IntPtr engineHandle, ref Guid key);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmFilterCreateEnumHandle0(IntPtr engineHandle, IntPtr enumTemplate, out IntPtr enumHandle);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmFilterEnum0(IntPtr engineHandle, IntPtr enumHandle, uint numEntriesRequested, out IntPtr entries, out uint numEntriesReturned);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmFilterDestroyEnumHandle0(IntPtr engineHandle, IntPtr enumHandle);

        [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)]
        public static extern uint FwpmGetAppIdFromFileName0(string fileName, out IntPtr appId);

        [DllImport("fwpuclnt.dll")]
        public static extern void FwpmFreeMemory0(ref IntPtr p);

        public static void Free(IntPtr p)
        {
            if (p != IntPtr.Zero) FwpmFreeMemory0(ref p);
        }

        public static string Hex(uint code) { return "0x" + code.ToString("X8"); }

        public static bool Denied(uint code) { return code == ERROR_ACCESS_DENIED || code == E_ACCESSDENIED; }

        public static string Explain(uint code)
        {
            switch (code)
            {
                case ERROR_ACCESS_DENIED:
                case E_ACCESSDENIED: return ", access denied: run as administrator";
                case 0x6BA:
                case 0x6D9:
                case 0x800706BA:
                case 0x800706D9: return ", the Base Filtering Engine (BFE) service is not running";
                case FWP_E_FILTER_NOT_FOUND: return ", filter not found";
                case FWP_E_SUBLAYER_NOT_FOUND: return ", sublayer not found";
                case 0x80320009: return ", already exists";
                case 0x8032000A: return ", still in use";
                case 0x80320012: return ", timed out waiting for another transaction";
                case 0x80320016: return ", lifetime mismatch";
                case 0x80320018: return ", too many boot-time filters";
                case 0x8032001E: return ", invalid flags";
                default: return "";
            }
        }

        /// <summary>Checks the struct sizes against the 64-bit C layout, so a wrong field fails before any call.</summary>
        public static void CheckLayout()
        {
            if (IntPtr.Size != 8) throw new InvalidOperationException("WFP code must run as a 64-bit process");
            Expect(typeof(FWPM_FILTER0), 200);
            Expect(typeof(FWPM_FILTER_CONDITION0), 40);
            Expect(typeof(FWPM_SESSION0), 72);
            Expect(typeof(FWPM_SUBLAYER0), 72);
            if (Marshal.OffsetOf(typeof(FWPM_FILTER0), "providerContext0").ToInt32() != 152 ||
                Marshal.OffsetOf(typeof(FWPM_FILTER0), "effectiveWeight").ToInt32() != 184)
                throw new InvalidOperationException("FWPM_FILTER0 field offsets are wrong");
        }

        static void Expect(Type t, int size)
        {
            int got = Marshal.SizeOf(t);
            if (got != size) throw new InvalidOperationException(t.Name + " is " + got + " bytes, expected " + size);
        }
    }

    /// <summary>Unmanaged memory for one batch of WFP calls; freed together.</summary>
    sealed class Mem : IDisposable
    {
        readonly List<IntPtr> _blocks = new List<IntPtr>();

        public IntPtr Alloc(int size)
        {
            IntPtr p = Marshal.AllocHGlobal(size);
            for (int i = 0; i < size; i++) Marshal.WriteByte(p, i, 0);
            _blocks.Add(p);
            return p;
        }

        public IntPtr Str(string s)
        {
            if (s == null) return IntPtr.Zero;
            IntPtr p = Marshal.StringToHGlobalUni(s);
            _blocks.Add(p);
            return p;
        }

        public IntPtr Struct(object value)
        {
            IntPtr p = Alloc(Marshal.SizeOf(value));
            Marshal.StructureToPtr(value, p, false);
            return p;
        }

        public N.FWPM_DISPLAY_DATA0 Display(string name, string description)
        {
            var d = new N.FWPM_DISPLAY_DATA0();
            d.name = Str(name);
            d.description = Str(description);
            return d;
        }

        public void Dispose()
        {
            foreach (IntPtr p in _blocks) Marshal.FreeHGlobal(p);
            _blocks.Clear();
        }
    }

    /// <summary>WFP app ids (FwpmGetAppIdFromFileName0); freed together.</summary>
    sealed class AppIds : IDisposable
    {
        readonly List<IntPtr> _ids = new List<IntPtr>();

        public IntPtr Get(string path)
        {
            IntPtr blob;
            uint r = N.FwpmGetAppIdFromFileName0(path, out blob);
            if (r != 0) throw new WfpException("app id of " + path, r);
            _ids.Add(blob);
            return blob;
        }

        public void Dispose()
        {
            foreach (IntPtr p in _ids) N.Free(p);
            _ids.Clear();
        }
    }

    /// <summary>One condition of a filter. Conditions on the same field are OR'd, on different fields AND'd.</summary>
    sealed class Cond
    {
        public Guid Field;
        public uint Type;
        public ulong Inline;     // FWP_UINT8 / 16 / 32
        public uint Addr, Mask;  // FWP_V4_ADDR_MASK, host byte order
        public IntPtr Blob;      // FWP_BYTE_BLOB_TYPE: an app id

        public static Cond UInt8(Guid f, byte v) { return new Cond { Field = f, Type = N.FWP_UINT8, Inline = v }; }
        public static Cond UInt16(Guid f, ushort v) { return new Cond { Field = f, Type = N.FWP_UINT16, Inline = v }; }
        public static Cond UInt32(Guid f, uint v) { return new Cond { Field = f, Type = N.FWP_UINT32, Inline = v }; }
        public static Cond AppId(IntPtr blob) { return new Cond { Field = N.CONDITION_ALE_APP_ID, Type = N.FWP_BYTE_BLOB_TYPE, Blob = blob }; }
        public static Cond RemoteV4(uint addr, uint mask) { return new Cond { Field = N.CONDITION_IP_REMOTE_ADDRESS, Type = N.FWP_V4_ADDR_MASK, Addr = addr, Mask = mask }; }

        public N.FWP_VALUE0 ToValue(Mem m)
        {
            var v = new N.FWP_VALUE0();
            v.type = Type;
            switch (Type)
            {
                case N.FWP_UINT8:
                case N.FWP_UINT16:
                case N.FWP_UINT32: v.value = new IntPtr(unchecked((long)Inline)); break;
                case N.FWP_BYTE_BLOB_TYPE: v.value = Blob; break;
                case N.FWP_V4_ADDR_MASK:
                    var am = new N.FWP_V4_ADDR_AND_MASK();
                    am.addr = Addr;
                    am.mask = Mask;
                    v.value = m.Struct(am);
                    break;
                default: throw new InvalidOperationException("unsupported condition type " + Type);
            }
            return v;
        }
    }

    sealed class FilterDef
    {
        public string Slot;      // e.g. "block/out4"; the boot-time copy adds "#boot"
        public string Name;
        public Guid Layer;
        public byte Weight;      // 0-15 inside the sublayer: the highest matching weight decides
        public bool Permit;
        public bool Boot;
        public Guid Key;
        public readonly List<Cond> Conds = new List<Cond>();
    }

    /// <summary>What the kill switch should look like on this machine.</summary>
    public sealed class Plan
    {
        /// <summary>The TUN adapter's IPv4 address: traffic from it goes through the Clash core.</summary>
        public string TunV4 = Guard.DefaultTun;
        /// <summary>Programs that may go out directly (the Clash core and its service); only existing files.</summary>
        public readonly List<string> CorePaths = new List<string>();
        /// <summary>Programs the user lets go out directly (direct-apps.txt); only existing files.</summary>
        public readonly List<string> DirectPaths = new List<string>();
        /// <summary>Also add the boot-time copy of every filter.</summary>
        public bool Boot = true;
        /// <summary>Self-tests only: every filter also requires this program, so nothing else is affected.</summary>
        public string OnlyApp;

        string Canonical()
        {
            var sb = new StringBuilder("v1|tun=").Append(TunV4).Append("|boot=").Append(Boot ? 1 : 0)
                .Append("|only=").Append(OnlyApp == null ? "" : OnlyApp.ToLowerInvariant()).Append("|core=");
            foreach (string p in CorePaths) sb.Append(p.ToLowerInvariant()).Append('|');
            // Only when there are any, so a plan without them keeps the Id it always had.
            if (DirectPaths.Count > 0)
            {
                sb.Append("|direct=");
                foreach (string p in DirectPaths) sb.Append(p.ToLowerInvariant()).Append('|');
            }
            return sb.ToString();
        }

        /// <summary>Changes whenever any setting changes; stored with the sublayer.</summary>
        public string Id
        {
            get
            {
                using (var sha = SHA1.Create())
                {
                    byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(Canonical()));
                    var sb = new StringBuilder();
                    for (int i = 0; i < 8; i++) sb.Append(h[i].ToString("x2"));
                    return sb.ToString();
                }
            }
        }

        public override string ToString()
        {
            return "TUN " + TunV4 + ", " + CorePaths.Count + " core program(s)" +
                   (DirectPaths.Count > 0 ? ", " + DirectPaths.Count + " direct program(s)" : "") + (Boot ? ", with boot-time copies" : "") +
                   (OnlyApp != null ? ", only for " + OnlyApp : "");
        }
    }

    /// <summary>What is in the engine now.</summary>
    public sealed class State
    {
        /// <summary>False when the engine could not be asked or gave an unexpected answer (see Error).</summary>
        public bool Known;
        public string Error = "";
        public bool SubLayer;
        /// <summary>Filters present, of Slots.</summary>
        public int Filters;
        /// <summary>Boot-time copies present, of Slots.</summary>
        public int BootFilters;
        public int Slots;
        /// <summary>All four block-everything-else filters are present.</summary>
        public bool BlockAll;
        /// <summary>Read with admin rights: Spec, Tun and Disabled are filled in.</summary>
        public bool Detailed;
        /// <summary>Filters that let the user's direct programs out, and their boot-time copies (not in Slots).</summary>
        public int DirectFilters, DirectBootFilters;
        public string Spec = "";
        public string Tun = "";
        public int Disabled;

        /// <summary>The kill switch is in place: the sublayer and its four block-everything-else filters.</summary>
        public bool On { get { return Known && SubLayer && BlockAll; } }

        public override string ToString()
        {
            if (!Known) return "unknown: " + Error;
            if (!SubLayer && Filters == 0 && BootFilters == 0) return "absent";
            var sb = new StringBuilder(On ? "on" : "incomplete");
            sb.Append(": sublayer=").Append(SubLayer).Append(" filters=").Append(Filters).Append('/').Append(Slots)
              .Append(" boot=").Append(BootFilters).Append('/').Append(Slots).Append(" blockAll=").Append(BlockAll);
            if (DirectFilters > 0 || DirectBootFilters > 0) sb.Append(" direct=").Append(DirectFilters).Append('+').Append(DirectBootFilters);
            if (Detailed) sb.Append(" tun=").Append(Tun).Append(" spec=").Append(Spec).Append(" disabled=").Append(Disabled);
            return sb.ToString();
        }
    }

    /// <summary>An open engine handle; a dynamic session's objects are deleted when it closes.</summary>
    public sealed class Engine : IDisposable
    {
        IntPtr _h;
        public IntPtr H { get { return _h; } }

        public static Engine Open(bool dynamic, string name)
        {
            using (var m = new Mem())
            {
                var s = new N.FWPM_SESSION0();
                s.displayData = m.Display(name, null);
                s.flags = dynamic ? N.FWPM_SESSION_FLAG_DYNAMIC : 0;
                s.txnWaitTimeoutInMSec = 30000;
                IntPtr h;
                uint r = N.FwpmEngineOpen0(IntPtr.Zero, N.RPC_C_AUTHN_WINNT, IntPtr.Zero, ref s, out h);
                if (r != 0) throw new WfpException("open the WFP engine", r);
                var e = new Engine();
                e._h = h;
                return e;
            }
        }

        /// <summary>Opens without a session: enough to read, and works without admin rights.</summary>
        public static Engine OpenPlain()
        {
            IntPtr h;
            uint r = N.FwpmEngineOpen0NoSession(IntPtr.Zero, N.RPC_C_AUTHN_WINNT, IntPtr.Zero, IntPtr.Zero, out h);
            if (r != 0) throw new WfpException("open the WFP engine", r);
            var e = new Engine();
            e._h = h;
            return e;
        }

        public void Begin() { Guard.Check(N.FwpmTransactionBegin0(_h, 0), "begin a transaction"); }
        public void Commit() { Guard.Check(N.FwpmTransactionCommit0(_h), "commit the transaction"); }
        public void AbortQuiet() { N.FwpmTransactionAbort0(_h); }

        public void Dispose()
        {
            if (_h != IntPtr.Zero)
            {
                N.FwpmEngineClose0(_h);
                _h = IntPtr.Zero;
            }
        }
    }

    public static class Guard
    {
        public const string DefaultTun = "198.18.0.1";
        public const string DefaultTunName = "Meta";

        static string _ns = "ClashGuard/wfp/v1";
        static ushort _weight = 0xFFFF;

        /// <summary>Self-tests: other keys and a lower sublayer weight, so a test never touches a real install.</summary>
        public static void UseTestKeys()
        {
            _ns = "ClashGuard/wfp-selftest/v1";
            _weight = 0xFFFE;
        }

        public static Guid SubLayerKey { get { return KeyOf("sublayer"); } }

        /// <summary>A fixed key per slot: an MD5 name-based GUID, stable across versions and machines.</summary>
        public static Guid KeyOf(string slot)
        {
            using (var md5 = MD5.Create())
            {
                byte[] b = md5.ComputeHash(Encoding.UTF8.GetBytes(_ns + "/" + slot));
                b[7] = (byte)((b[7] & 0x0F) | 0x30); // version 3 (Guid(byte[]) stores the version in byte 7)
                b[8] = (byte)((b[8] & 0x3F) | 0x80); // RFC 4122 variant
                return new Guid(b);
            }
        }

        static readonly Guid[] All = { N.LAYER_CONNECT_V4, N.LAYER_CONNECT_V6, N.LAYER_RECV_ACCEPT_V4, N.LAYER_RECV_ACCEPT_V6 };
        static readonly Guid[] V4 = { N.LAYER_CONNECT_V4, N.LAYER_RECV_ACCEPT_V4 };
        static readonly Guid[] V6 = { N.LAYER_CONNECT_V6, N.LAYER_RECV_ACCEPT_V6 };
        static readonly Guid[] Out = { N.LAYER_CONNECT_V4, N.LAYER_CONNECT_V6 };

        // Same ranges as the old ClashGuard LAN firewall rule.
        static readonly uint[][] Lan =
        {
            new uint[] { 0x0A000000, 0xFF000000 }, // 10.0.0.0/8
            new uint[] { 0xAC100000, 0xFFF00000 }, // 172.16.0.0/12
            new uint[] { 0xC0A80000, 0xFFFF0000 }, // 192.168.0.0/16
            new uint[] { 0xA9FE0000, 0xFFFF0000 }, // 169.254.0.0/16
            new uint[] { 0x64400000, 0xFFC00000 }, // 100.64.0.0/10
        };

        static string Tag(Guid layer)
        {
            if (layer == N.LAYER_CONNECT_V4) return "out4";
            if (layer == N.LAYER_CONNECT_V6) return "out6";
            if (layer == N.LAYER_RECV_ACCEPT_V4) return "in4";
            return "in6";
        }

        /// <summary>The slots of the user's direct programs: there only when the list has any.</summary>
        public static string[] DirectSlots
        {
            get
            {
                var list = new List<string>();
                AddSlots(list, "direct", All);
                return list.ToArray();
            }
        }

        /// <summary>Every slot a complete kill switch can have (the block slots first).</summary>
        public static string[] AllSlots
        {
            get
            {
                var list = new List<string>();
                AddSlots(list, "block", All);
                AddSlots(list, "core", All);
                AddSlots(list, "loopback", All);
                AddSlots(list, "tun", V4);
                AddSlots(list, "dhcp", V4);
                AddSlots(list, "dhcp6", V6);
                AddSlots(list, "dns", Out);
                AddSlots(list, "lan", V4);
                return list.ToArray();
            }
        }

        static void AddSlots(List<string> list, string role, Guid[] layers)
        {
            foreach (Guid l in layers) list.Add(role + "/" + Tag(l));
        }

        /// <summary>The filters of a plan. Without <paramref name="ids"/> the app id conditions are left out (enough to compare keys).</summary>
        static List<FilterDef> Defs(Plan p, AppIds ids)
        {
            var defs = new List<FilterDef>();
            Cond only = p.OnlyApp != null && ids != null ? Cond.AppId(ids.Get(p.OnlyApp)) : null;
            bool test = p.OnlyApp != null;

            // 15: the Clash core and its service go anywhere: they reach the nodes over the real network.
            // Left out of self-tests, where the app id conditions would OR with the test program.
            if (!test && p.CorePaths.Count > 0)
            {
                var conds = new List<Cond>();
                if (ids != null) foreach (string path in p.CorePaths) conds.Add(Cond.AppId(ids.Get(path)));
                Add(defs, "core", "permit the Clash core", All, 15, true, conds, null);
            }

            // 15: the programs the user lets go out directly (ToDesk, Steam...), with their real IP.
            if (!test && p.DirectPaths.Count > 0)
            {
                var conds = new List<Cond>();
                if (ids != null) foreach (string path in p.DirectPaths) conds.Add(Cond.AppId(ids.Get(path)));
                Add(defs, "direct", "permit the programs set to go direct", All, 15, true, conds, null);
            }

            Add(defs, "loopback", "permit loopback", All, 14, true,
                new List<Cond> { Cond.UInt32(N.CONDITION_INTERFACE_TYPE, N.IF_TYPE_SOFTWARE_LOOPBACK) }, only);

            Add(defs, "tun", "permit the TUN (" + p.TunV4 + ")", V4, 13, true,
                new List<Cond> { Cond.UInt32(N.CONDITION_IP_LOCAL_ADDRESS, HostOrder(IPAddress.Parse(p.TunV4))) }, only);

            Add(defs, "dhcp", "permit DHCP", V4, 12, true, new List<Cond>
            {
                Cond.UInt8(N.CONDITION_IP_PROTOCOL, N.IPPROTO_UDP),
                Cond.UInt16(N.CONDITION_IP_LOCAL_PORT, 68),
                Cond.UInt16(N.CONDITION_IP_REMOTE_PORT, 67),
            }, only);
            Add(defs, "dhcp6", "permit DHCPv6", V6, 12, true, new List<Cond>
            {
                Cond.UInt8(N.CONDITION_IP_PROTOCOL, N.IPPROTO_UDP),
                Cond.UInt16(N.CONDITION_IP_LOCAL_PORT, 546),
                Cond.UInt16(N.CONDITION_IP_REMOTE_PORT, 547),
            }, only);

            // 11: DNS that does not go through the TUN (to the router, say) is blocked, so the ISP
            // does not see the names while the proxy is down. Above the LAN permit.
            Add(defs, "dns", "block DNS outside the TUN (53, 853)", Out, 11, false, new List<Cond>
            {
                Cond.UInt16(N.CONDITION_IP_REMOTE_PORT, 53),
                Cond.UInt16(N.CONDITION_IP_REMOTE_PORT, 853),
            }, only);

            var lan = new List<Cond>();
            foreach (uint[] r in Lan) lan.Add(Cond.RemoteV4(r[0], r[1]));
            Add(defs, "lan", "permit the local network", V4, 10, true, lan, only);

            Add(defs, "block", "block everything else", All, 0, false, new List<Cond>(), only);

            if (p.Boot)
            {
                int n = defs.Count;
                for (int i = 0; i < n; i++)
                {
                    FilterDef d = defs[i];
                    var b = new FilterDef { Slot = d.Slot + "#boot", Name = d.Name, Layer = d.Layer, Weight = d.Weight, Permit = d.Permit, Boot = true };
                    b.Key = KeyOf(b.Slot);
                    b.Conds.AddRange(d.Conds);
                    defs.Add(b);
                }
            }
            return defs;
        }

        static void Add(List<FilterDef> defs, string role, string name, Guid[] layers, byte weight, bool permit, List<Cond> conds, Cond only)
        {
            foreach (Guid layer in layers)
            {
                var d = new FilterDef { Slot = role + "/" + Tag(layer), Name = name, Layer = layer, Weight = weight, Permit = permit };
                d.Key = KeyOf(d.Slot);
                d.Conds.AddRange(conds);
                if (only != null) d.Conds.Add(only);
                defs.Add(d);
            }
        }

        public static uint HostOrder(IPAddress a)
        {
            byte[] b = a.GetAddressBytes();
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        internal static void Check(uint r, string what)
        {
            if (r != 0) throw new WfpException(what, r);
        }

        // ------------------------------------------------------------------ plan

        /// <summary>
        /// The plan for this machine: the existing files among <paramref name="corePaths"/>, and the
        /// TUN address from the adapter if it is up, else the address the installed filters use,
        /// else 198.18.0.1.
        /// </summary>
        public static Plan MakePlan(string[] corePaths, string tunName)
        {
            return MakePlan(corePaths, tunName, null);
        }

        /// <summary>The same, and the programs the user lets go out directly (existing files only).</summary>
        public static Plan MakePlan(string[] corePaths, string tunName, string[] directPaths)
        {
            var p = new Plan();
            string tun = FindTunV4(string.IsNullOrEmpty(tunName) ? DefaultTunName : tunName);
            if (tun == null)
            {
                try { tun = Stored("tun"); }
                catch (WfpException) { tun = null; }
            }
            if (!string.IsNullOrEmpty(tun)) p.TunV4 = tun;
            if (corePaths != null)
            {
                foreach (string c in corePaths)
                {
                    if (string.IsNullOrEmpty(c)) continue;
                    string full;
                    try { full = Path.GetFullPath(c); }
                    catch (Exception) { continue; }
                    if (!File.Exists(full)) continue;
                    bool dup = false;
                    foreach (string e in p.CorePaths) if (string.Equals(e, full, StringComparison.OrdinalIgnoreCase)) dup = true;
                    if (!dup) p.CorePaths.Add(full);
                }
            }
            p.CorePaths.Sort(StringComparer.OrdinalIgnoreCase);
            if (directPaths != null)
            {
                foreach (string c in directPaths)
                {
                    string full = ExistingFile(c);
                    if (full == null || Contains(p.CorePaths, full) || Contains(p.DirectPaths, full)) continue;
                    p.DirectPaths.Add(full);
                }
            }
            p.DirectPaths.Sort(StringComparer.OrdinalIgnoreCase);
            return p;
        }

        static string ExistingFile(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Trim().Length == 0) return null;
            try
            {
                string full = Path.GetFullPath(path.Trim());
                return File.Exists(full) ? full : null;
            }
            catch (Exception) { return null; }
        }

        static bool Contains(List<string> list, string path)
        {
            foreach (string e in list) if (string.Equals(e, path, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>The IPv4 address of the TUN adapter (by name, or a Meta/Mihomo tunnel description) when it is up.</summary>
        public static string FindTunV4(string name)
        {
            foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || !IsTun(n, name)) continue;
                foreach (UnicastIPAddressInformation a in n.GetIPProperties().UnicastAddresses)
                {
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address) && !IsApipa(a.Address))
                        return a.Address.ToString();
                }
            }
            return null;
        }

        static bool IsTun(NetworkInterface n, string name)
        {
            string d = n.Description ?? "";
            return string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase) ||
                   d.IndexOf("Meta Tunnel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   d.IndexOf("Mihomo", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool IsApipa(IPAddress a)
        {
            byte[] b = a.GetAddressBytes();
            return b[0] == 169 && b[1] == 254;
        }

        /// <summary>A value stored with the installed sublayer ("tun", "spec", ...); null when absent. Needs admin.</summary>
        public static string Stored(string name)
        {
            using (Engine e = Engine.OpenPlain())
            {
                string desc = SubLayerDescription(e);
                return desc == null ? null : Token(desc, name);
            }
        }

        static string SubLayerDescription(Engine e)
        {
            Guid k = SubLayerKey;
            IntPtr p;
            uint r = N.FwpmSubLayerGetByKey0(e.H, ref k, out p);
            if (r == N.FWP_E_SUBLAYER_NOT_FOUND) return null;
            Check(r, "read the sublayer");
            try
            {
                var s = (N.FWPM_SUBLAYER0)Marshal.PtrToStructure(p, typeof(N.FWPM_SUBLAYER0));
                return s.displayData.description == IntPtr.Zero ? "" : Marshal.PtrToStringUni(s.displayData.description);
            }
            finally { N.Free(p); }
        }

        static string Token(string desc, string name)
        {
            foreach (string part in desc.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq > 0 && part.Substring(0, eq).Trim() == name) return part.Substring(eq + 1).Trim();
            }
            return null;
        }

        // ------------------------------------------------------------------ change

        /// <summary>
        /// Puts the plan in place in one transaction: whatever ClashGuard had in the engine is
        /// replaced, so there is no moment without the block filters. Needs admin.
        /// </summary>
        public static void Apply(Plan p)
        {
            N.CheckLayout();
            using (var ids = new AppIds())
            using (var m = new Mem())
            using (Engine e = Engine.Open(false, "ClashGuard kill switch"))
            {
                List<FilterDef> defs = Defs(p, ids);
                e.Begin();
                bool done = false;
                try
                {
                    DeleteOurs(e, true);
                    Guid k = SubLayerKey;
                    uint r = N.FwpmSubLayerDeleteByKey0(e.H, ref k);
                    if (r != 0 && r != N.FWP_E_SUBLAYER_NOT_FOUND) Check(r, "delete the old sublayer");

                    var s = new N.FWPM_SUBLAYER0();
                    s.subLayerKey = k;
                    s.displayData = m.Display("ClashGuard kill switch",
                        "spec=" + p.Id + ";tun=" + p.TunV4 + ";core=" + p.CorePaths.Count + ";boot=" + (p.Boot ? 1 : 0) +
                        (p.DirectPaths.Count > 0 ? ";direct=" + p.DirectPaths.Count : ""));
                    s.flags = N.FWPM_SUBLAYER_FLAG_PERSISTENT;
                    s.weight = _weight;
                    Check(N.FwpmSubLayerAdd0(e.H, ref s, IntPtr.Zero), "add the sublayer");

                    foreach (FilterDef d in defs) AddFilter(e, m, d, k, d.Boot ? N.FWPM_FILTER_FLAG_BOOTTIME : N.FWPM_FILTER_FLAG_PERSISTENT);
                    e.Commit();
                    done = true;
                }
                finally
                {
                    if (!done) e.AbortQuiet();
                }
            }
        }

        static void AddFilter(Engine e, Mem m, FilterDef d, Guid subLayer, uint flags)
        {
            int n = d.Conds.Count;
            int size = Marshal.SizeOf(typeof(N.FWPM_FILTER_CONDITION0));
            IntPtr conds = n > 0 ? m.Alloc(size * n) : IntPtr.Zero;
            for (int i = 0; i < n; i++)
            {
                var fc = new N.FWPM_FILTER_CONDITION0();
                fc.fieldKey = d.Conds[i].Field;
                fc.matchType = N.FWP_MATCH_EQUAL;
                fc.conditionValue = d.Conds[i].ToValue(m);
                Marshal.StructureToPtr(fc, new IntPtr(conds.ToInt64() + i * size), false);
            }

            var f = new N.FWPM_FILTER0();
            f.filterKey = d.Key;
            f.displayData = m.Display("ClashGuard: " + d.Name + " (" + Tag(d.Layer) + (d.Boot ? ", boot-time" : "") + ")", null);
            f.flags = flags;
            f.layerKey = d.Layer;
            f.subLayerKey = subLayer;
            f.weight = new N.FWP_VALUE0 { type = N.FWP_UINT8, value = new IntPtr(d.Weight) };
            f.numFilterConditions = (uint)n;
            f.filterCondition = conds;
            f.action = new N.FWPM_ACTION0 { type = d.Permit ? N.FWP_ACTION_PERMIT : N.FWP_ACTION_BLOCK };
            ulong id;
            Check(N.FwpmFilterAdd0(e.H, ref f, IntPtr.Zero, out id), "add filter " + d.Slot);
        }

        /// <summary>
        /// Removes every ClashGuard filter and the sublayer; returns how many filters were deleted.
        /// One transaction first; if that fails, one by one, the block filters first. Needs admin.
        /// </summary>
        public static int Remove()
        {
            using (Engine e = Engine.Open(false, "ClashGuard kill switch removal"))
            {
                e.Begin();
                bool done = false;
                int n = 0;
                try
                {
                    n = DeleteOurs(e, true);
                    Guid k = SubLayerKey;
                    uint r = N.FwpmSubLayerDeleteByKey0(e.H, ref k);
                    if (r != 0 && r != N.FWP_E_SUBLAYER_NOT_FOUND) Check(r, "delete the sublayer");
                    e.Commit();
                    done = true;
                }
                catch (Exception) { }
                finally
                {
                    if (!done) e.AbortQuiet();
                }
                if (done) return n;

                // Best effort outside a transaction: each delete takes effect at once.
                n = DeleteOurs(e, false);
                Guid key = SubLayerKey;
                N.FwpmSubLayerDeleteByKey0(e.H, ref key);
                return n;
            }
        }

        /// <summary>Self-tests: deletes only the persistent filters or only the boot-time copies. Needs admin.</summary>
        public static int DeleteCopies(bool boot)
        {
            using (Engine e = Engine.Open(false, "ClashGuard self-test"))
            {
                int n = 0;
                foreach (string slot in AllSlots)
                {
                    Guid k = KeyOf(boot ? slot + "#boot" : slot);
                    if (N.FwpmFilterDeleteByKey0(e.H, ref k) == 0) n++;
                }
                return n;
            }
        }

        static int DeleteOurs(Engine e, bool strict)
        {
            // The block filters first: deleting them is what opens the network.
            var keys = new List<Guid>();
            foreach (string slot in AllSlots)
            {
                if (!slot.StartsWith("block/")) continue;
                keys.Add(KeyOf(slot));
                keys.Add(KeyOf(slot + "#boot"));
            }
            try
            {
                foreach (Guid g in EnumOurs(e)) if (!keys.Contains(g)) keys.Add(g);
            }
            catch (WfpException) { if (strict) throw; }
            var slots = new List<string>(AllSlots);
            slots.AddRange(DirectSlots);
            foreach (string slot in slots)
            {
                Guid a = KeyOf(slot), b = KeyOf(slot + "#boot");
                if (!keys.Contains(a)) keys.Add(a);
                if (!keys.Contains(b)) keys.Add(b);
            }

            int n = 0;
            foreach (Guid g in keys)
            {
                Guid k = g;
                uint r = N.FwpmFilterDeleteByKey0(e.H, ref k);
                if (r == 0) n++;
                else if (r != N.FWP_E_FILTER_NOT_FOUND && strict) Check(r, "delete filter " + k);
            }
            return n;
        }

        /// <summary>Keys of every filter in the ClashGuard sublayer. Needs admin.</summary>
        static List<Guid> EnumOurs(Engine e)
        {
            var list = new List<Guid>();
            Guid ours = SubLayerKey;
            IntPtr handle;
            Check(N.FwpmFilterCreateEnumHandle0(e.H, IntPtr.Zero, out handle), "list filters");
            try
            {
                const uint batch = 512;
                while (true)
                {
                    IntPtr entries;
                    uint got;
                    Check(N.FwpmFilterEnum0(e.H, handle, batch, out entries, out got), "list filters");
                    try
                    {
                        for (int i = 0; i < got; i++)
                        {
                            IntPtr fp = Marshal.ReadIntPtr(entries, i * IntPtr.Size);
                            var f = (N.FWPM_FILTER0)Marshal.PtrToStructure(fp, typeof(N.FWPM_FILTER0));
                            if (f.subLayerKey == ours) list.Add(f.filterKey);
                        }
                    }
                    finally { N.Free(entries); }
                    if (got < batch) break;
                }
            }
            finally { N.FwpmFilterDestroyEnumHandle0(e.H, handle); }
            return list;
        }

        // ------------------------------------------------------------------ read

        /// <summary>
        /// What is installed. Works without admin rights: a filter that exists but may not be read
        /// answers "access denied", a missing one "not found". A made-up key is asked first, so a
        /// system that answers differently reads as unknown instead of as present.
        /// </summary>
        public static State Read()
        {
            var s = new State();
            s.Slots = AllSlots.Length;
            if (IntPtr.Size != 8) { s.Error = "needs a 64-bit process"; return s; }
            Engine e;
            try { e = Engine.OpenPlain(); }
            catch (WfpException x) { s.Error = x.Message; return s; }
            using (e)
            {
                bool dummy;
                int probe = FilterState(e, Guid.NewGuid(), s, out dummy);
                if (probe != 0)
                {
                    if (probe > 0) s.Error = "a made-up filter key reads as present; cannot tell";
                    return s;
                }

                Guid k = SubLayerKey;
                IntPtr p;
                uint r = N.FwpmSubLayerGetByKey0(e.H, ref k, out p);
                if (r == 0)
                {
                    s.SubLayer = true;
                    s.Detailed = true;
                    try
                    {
                        var sl = (N.FWPM_SUBLAYER0)Marshal.PtrToStructure(p, typeof(N.FWPM_SUBLAYER0));
                        string desc = sl.displayData.description == IntPtr.Zero ? "" : Marshal.PtrToStringUni(sl.displayData.description);
                        s.Spec = Token(desc, "spec") ?? "";
                        s.Tun = Token(desc, "tun") ?? "";
                    }
                    finally { N.Free(p); }
                }
                else if (N.Denied(r)) s.SubLayer = true;
                else if (r != N.FWP_E_SUBLAYER_NOT_FOUND)
                {
                    s.Error = "read the sublayer failed (" + N.Hex(r) + N.Explain(r) + ")";
                    return s;
                }

                int blocks = 0;
                foreach (string slot in AllSlots)
                {
                    bool disabled;
                    int a = FilterState(e, KeyOf(slot), s, out disabled);
                    if (a < 0) return s;
                    if (a > 0)
                    {
                        s.Filters++;
                        if (disabled) s.Disabled++;
                        if (slot.StartsWith("block/") && !disabled) blocks++;
                    }
                    int b = FilterState(e, KeyOf(slot + "#boot"), s, out disabled);
                    if (b < 0) return s;
                    if (b > 0) s.BootFilters++;
                }
                s.BlockAll = blocks == 4;
                foreach (string slot in DirectSlots)
                {
                    bool disabled;
                    int a = FilterState(e, KeyOf(slot), s, out disabled);
                    if (a < 0) return s;
                    if (a > 0) s.DirectFilters++;
                    int b = FilterState(e, KeyOf(slot + "#boot"), s, out disabled);
                    if (b < 0) return s;
                    if (b > 0) s.DirectBootFilters++;
                }
                s.Known = true;
            }
            return s;
        }

        /// <summary>1 present, 0 absent, -1 error (in s.Error).</summary>
        static int FilterState(Engine e, Guid key, State s, out bool disabled)
        {
            disabled = false;
            IntPtr p;
            uint r = N.FwpmFilterGetByKey0(e.H, ref key, out p);
            if (r == 0)
            {
                try
                {
                    var f = (N.FWPM_FILTER0)Marshal.PtrToStructure(p, typeof(N.FWPM_FILTER0));
                    disabled = (f.flags & N.FWPM_FILTER_FLAG_DISABLED) != 0;
                }
                finally { N.Free(p); }
                return 1;
            }
            if (N.Denied(r)) return 1;
            if (r == N.FWP_E_FILTER_NOT_FOUND) return 0;
            s.Error = "read filter " + key + " failed (" + N.Hex(r) + N.Explain(r) + ")";
            return -1;
        }

        /// <summary>
        /// "" when exactly the plan is in place, else what differs (missing, disabled or extra
        /// filters, or other settings). Needs admin.
        /// </summary>
        public static string Verify(Plan p)
        {
            using (Engine e = Engine.OpenPlain())
            {
                string desc = SubLayerDescription(e);
                if (desc == null) return "sublayer missing";
                string spec = Token(desc, "spec");
                if (spec != p.Id) return "settings changed (installed: " + desc + "; wanted: " + p + ")";

                var want = new List<Guid>();
                foreach (FilterDef d in Defs(p, null))
                {
                    want.Add(d.Key);
                    Guid k = d.Key;
                    IntPtr fp;
                    uint r = N.FwpmFilterGetByKey0(e.H, ref k, out fp);
                    if (r == N.FWP_E_FILTER_NOT_FOUND) return "filter missing: " + d.Slot;
                    Check(r, "read filter " + d.Slot);
                    try
                    {
                        var f = (N.FWPM_FILTER0)Marshal.PtrToStructure(fp, typeof(N.FWPM_FILTER0));
                        if ((f.flags & N.FWPM_FILTER_FLAG_DISABLED) != 0) return "filter disabled by the engine: " + d.Slot;
                    }
                    finally { N.Free(fp); }
                }
                int extra = 0;
                foreach (Guid g in EnumOurs(e)) if (!want.Contains(g)) extra++;
                if (extra > 0) return extra + " unexpected filter(s) in the sublayer";
                return "";
            }
        }

        // ------------------------------------------------------------------ probes

        /// <summary>
        /// Tries what a program getting around the proxy would do: a TCP connection bound to the
        /// physical adapter, to a domestic server (reachable without the proxy in China).
        /// Returns "blocked" (refused by a filter: WSAEACCES), "open", "timeout", "refused",
        /// "no-adapter" or "error N", followed by details.
        /// </summary>
        public static string ProbeBypass(int timeoutMs)
        {
            string adapter;
            IPAddress local = PhysicalV4(out adapter);
            if (local == null) return "no-adapter (no connected adapter with a gateway besides the TUN)";
            string last = "";
            foreach (string t in new[] { "223.5.5.5", "223.6.6.6", "119.29.29.29" })
            {
                string r = TryConnect(local, IPAddress.Parse(t), 443, timeoutMs);
                last = r + " (" + t + ":443 from " + adapter + ")";
                if (r == "blocked" || r == "open") return last;
            }
            return last;
        }

        /// <summary>The IPv4 address of the connected adapter with a gateway that is not the TUN.</summary>
        public static IPAddress PhysicalV4(out string adapter)
        {
            adapter = "";
            foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                if (n.NetworkInterfaceType == NetworkInterfaceType.Loopback || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                if (IsTun(n, DefaultTunName)) continue;
                IPInterfaceProperties props = n.GetIPProperties();
                bool gw = false;
                foreach (GatewayIPAddressInformation g in props.GatewayAddresses)
                    if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) gw = true;
                if (!gw) continue;
                foreach (UnicastIPAddressInformation a in props.UnicastAddresses)
                {
                    if (a.Address.AddressFamily != AddressFamily.InterNetwork || IsApipa(a.Address)) continue;
                    byte[] b = a.Address.GetAddressBytes();
                    if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) continue; // the TUN range
                    adapter = n.Name;
                    return a.Address;
                }
            }
            return null;
        }

        static string TryConnect(IPAddress local, IPAddress remote, int port, int timeoutMs)
        {
            using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                try
                {
                    s.Bind(new IPEndPoint(local, 0));
                    IAsyncResult ar = s.BeginConnect(new IPEndPoint(remote, port), null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return "timeout";
                    s.EndConnect(ar);
                    return "open";
                }
                catch (SocketException x)
                {
                    if (x.SocketErrorCode == SocketError.AccessDenied) return "blocked";
                    if (x.SocketErrorCode == SocketError.ConnectionRefused) return "refused";
                    if (x.SocketErrorCode == SocketError.TimedOut) return "timeout";
                    return "error " + (int)x.SocketErrorCode;
                }
            }
        }

        /// <summary>
        /// Acceptance test 9 (direct mode): blocks outbound connections to these IPv4 addresses
        /// until the returned handle is disposed, or the process ends. A dynamic session in a
        /// sublayer of its own: its block beats the core's soft permit. Needs admin.
        /// </summary>
        public static Engine BlockRemote(string[] ips)
        {
            N.CheckLayout();
            Engine e = Engine.Open(true, "ClashGuard acceptance test");
            try
            {
                using (var m = new Mem())
                {
                    e.Begin();
                    var s = new N.FWPM_SUBLAYER0();
                    s.subLayerKey = Guid.NewGuid();
                    s.displayData = m.Display("ClashGuard acceptance test", "removed when the test ends");
                    s.weight = 0x8000;
                    Check(N.FwpmSubLayerAdd0(e.H, ref s, IntPtr.Zero), "add the test sublayer");
                    var d = new FilterDef { Slot = "test/out4", Name = "acceptance test: dead residential", Layer = N.LAYER_CONNECT_V4, Weight = 15, Permit = false, Key = Guid.NewGuid() };
                    foreach (string ip in ips) d.Conds.Add(Cond.RemoteV4(HostOrder(IPAddress.Parse(ip)), 0xFFFFFFFF));
                    AddFilter(e, m, d, s.subLayerKey, 0);
                    e.Commit();
                }
                return e;
            }
            catch
            {
                e.Dispose();
                throw;
            }
        }
    }
}
