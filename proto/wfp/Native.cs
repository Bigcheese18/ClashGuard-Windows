using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace WfpProto
{
    /// <summary>
    /// The WFP (fwpuclnt.dll) and IP helper calls the prototype uses, with the structs laid
    /// out as on 64-bit Windows. Every pointer is an IntPtr into memory from <see cref="Mem"/>.
    /// </summary>
    static class Native
    {
        public const uint RPC_C_AUTHN_WINNT = 10;
        public const uint FWPM_SESSION_FLAG_DYNAMIC = 0x1;
        public const uint INFINITE = 0xFFFFFFFF;

        public const uint FWP_ACTION_BLOCK = 0x1001;   // FWP_ACTION_FLAG_TERMINATING | 1
        public const uint FWP_ACTION_PERMIT = 0x1002;  // FWP_ACTION_FLAG_TERMINATING | 2

        // FWP_DATA_TYPE
        public const uint FWP_EMPTY = 0;
        public const uint FWP_UINT8 = 1;
        public const uint FWP_UINT16 = 2;
        public const uint FWP_UINT32 = 3;
        public const uint FWP_UINT64 = 4;
        public const uint FWP_BYTE_ARRAY16_TYPE = 11;
        public const uint FWP_BYTE_BLOB_TYPE = 12;
        public const uint FWP_V4_ADDR_MASK = 0x100;
        public const uint FWP_V6_ADDR_MASK = 0x101;

        public const uint FWP_MATCH_EQUAL = 0;

        public const uint IF_TYPE_SOFTWARE_LOOPBACK = 24;
        public const byte IPPROTO_TCP = 6;
        public const byte IPPROTO_UDP = 17;

        public const uint FWP_E_ALREADY_EXISTS = 0x80320009;
        public const uint E_ACCESSDENIED = 0x80070005;

        // Filtering layers (fwpmu.h).
        public static readonly Guid LAYER_ALE_AUTH_CONNECT_V4 = new Guid("c38d57d1-05a7-4c33-904f-7fbceee60e82");
        public static readonly Guid LAYER_ALE_AUTH_CONNECT_V6 = new Guid("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
        public static readonly Guid LAYER_ALE_AUTH_RECV_ACCEPT_V4 = new Guid("e1cd9fe7-f4b5-4273-96c0-592e487b8650");
        public static readonly Guid LAYER_ALE_AUTH_RECV_ACCEPT_V6 = new Guid("a3b42c97-9f04-4672-b87e-cee9c483257f");

        // Filter condition fields (fwpmu.h).
        public static readonly Guid CONDITION_ALE_APP_ID = new Guid("d78e1e87-8644-4ea5-9437-d809ecefc971");
        public static readonly Guid CONDITION_IP_LOCAL_ADDRESS = new Guid("d9ee00de-c1ef-4617-bfe3-ffd8f5a08957");
        public static readonly Guid CONDITION_IP_REMOTE_ADDRESS = new Guid("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
        public static readonly Guid CONDITION_IP_LOCAL_PORT = new Guid("0c1ba1af-5765-453f-af22-a8f791ac775b");
        public static readonly Guid CONDITION_IP_REMOTE_PORT = new Guid("c35a604d-d22b-4e1a-91b4-68f674ee674b");
        public static readonly Guid CONDITION_IP_PROTOCOL = new Guid("3971ef2b-623e-4f9a-8cb1-6e79b806b9a7");
        public static readonly Guid CONDITION_IP_LOCAL_INTERFACE = new Guid("4cd62a49-59c3-4969-b7f3-bda5d32890a4");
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
        public struct FWPM_PROVIDER0
        {
            public Guid providerKey;
            public FWPM_DISPLAY_DATA0 displayData;
            public uint flags;
            public FWP_BYTE_BLOB providerData;
            public IntPtr serviceName;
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

        /// <summary>FWP_VALUE0 and FWP_CONDITION_VALUE0: 8- to 32-bit values sit in the union itself, the rest are pointers.</summary>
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
        public static extern uint FwpmProviderAdd0(IntPtr engineHandle, ref FWPM_PROVIDER0 provider, IntPtr sd);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmSubLayerAdd0(IntPtr engineHandle, ref FWPM_SUBLAYER0 subLayer, IntPtr sd);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmSubLayerGetByKey0(IntPtr engineHandle, ref Guid key, out IntPtr subLayer);

        [DllImport("fwpuclnt.dll")]
        public static extern uint FwpmFilterAdd0(IntPtr engineHandle, ref FWPM_FILTER0 filter, IntPtr sd, out ulong id);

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

        [DllImport("iphlpapi.dll")]
        public static extern uint ConvertInterfaceGuidToLuid(ref Guid interfaceGuid, out ulong luid);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll")]
        public static extern uint GetOEMCP();

        public delegate bool ConsoleCtrlHandler(uint ctrlType);

        [DllImport("kernel32.dll")]
        public static extern bool SetConsoleCtrlHandler(ConsoleCtrlHandler handler, bool add);

        /// <summary>Full path of a running process, or null (needs no more than PROCESS_QUERY_LIMITED_INFORMATION).</summary>
        public static string ProcessPath(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            finally { CloseHandle(h); }
        }

        public static string Hex(uint code) { return "0x" + code.ToString("X8"); }

        /// <summary>Checks the struct sizes against the 64-bit C layout, so a wrong field shows before any call.</summary>
        public static void CheckLayout()
        {
            var want = new Dictionary<string, int[]>
            {
                { "FWPM_FILTER0", new[] { Marshal.SizeOf(typeof(FWPM_FILTER0)), 200 } },
                { "FWPM_FILTER_CONDITION0", new[] { Marshal.SizeOf(typeof(FWPM_FILTER_CONDITION0)), 40 } },
                { "FWPM_SESSION0", new[] { Marshal.SizeOf(typeof(FWPM_SESSION0)), 72 } },
                { "FWPM_PROVIDER0", new[] { Marshal.SizeOf(typeof(FWPM_PROVIDER0)), 64 } },
                { "FWPM_SUBLAYER0", new[] { Marshal.SizeOf(typeof(FWPM_SUBLAYER0)), 72 } },
            };
            if (IntPtr.Size != 8) throw new InvalidOperationException("要用 64 位运行");
            foreach (var kv in want)
                if (kv.Value[0] != kv.Value[1])
                    throw new InvalidOperationException(kv.Key + " 大小是 " + kv.Value[0] + "，应为 " + kv.Value[1]);
            if (Marshal.OffsetOf(typeof(FWPM_FILTER0), "providerContext0").ToInt32() != 152 ||
                Marshal.OffsetOf(typeof(FWPM_FILTER0), "effectiveWeight").ToInt32() != 184)
                throw new InvalidOperationException("FWPM_FILTER0 字段偏移不对");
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

        public IntPtr Struct<T>(T value) where T : struct
        {
            IntPtr p = Alloc(Marshal.SizeOf(typeof(T)));
            Marshal.StructureToPtr(value, p, false);
            return p;
        }

        public IntPtr Bytes(byte[] b)
        {
            IntPtr p = Alloc(b.Length);
            Marshal.Copy(b, 0, p, b.Length);
            return p;
        }

        public IntPtr UInt64(ulong v)
        {
            IntPtr p = Alloc(8);
            Marshal.WriteInt64(p, unchecked((long)v));
            return p;
        }

        public Native.FWPM_DISPLAY_DATA0 Display(string name, string description)
        {
            return new Native.FWPM_DISPLAY_DATA0 { name = Str(name), description = Str(description) };
        }

        public void Dispose()
        {
            foreach (IntPtr p in _blocks) Marshal.FreeHGlobal(p);
            _blocks.Clear();
        }
    }
}
