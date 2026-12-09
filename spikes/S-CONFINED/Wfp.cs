using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ConfinedSpike;

/// <summary>
/// Windows Filtering Platform filters keyed on one user SID (FWPM_CONDITION_ALE_USER_ID). The session is DYNAMIC: every filter lives
/// only as long as the engine handle, so a crashed runner leaves no filter behind (and, with the job's kill-on-close, no child either).
/// </summary>
internal sealed unsafe class WfpSession : IDisposable
{
    static readonly Guid ConnectV4 = new("c38d57d1-05a7-4c33-904f-7fbceee60e82");
    static readonly Guid ConnectV6 = new("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
    static readonly Guid ListenV4 = new("88bb5dad-76d7-4227-9c71-df0a3ed7be7e");
    static readonly Guid ListenV6 = new("7ac9de24-17dd-4814-b4bd-a9fbc95a321b");
    static readonly Guid CondUserId = new("af043a0a-b34d-4f86-979c-c90371af6e66");
    static readonly Guid CondRemoteAddr = new("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
    static readonly Guid CondRemotePort = new("c35a604d-d22b-4e1a-91b4-68f674ee674b");

    const int FWP_UINT16 = 2, FWP_UINT32 = 3, FWP_UINT8 = 1, FWP_SECURITY_DESCRIPTOR_TYPE = 14;
    const int FWP_MATCH_EQUAL = 0;
    const int FWP_ACTION_BLOCK = 0x1001, FWP_ACTION_PERMIT = 0x1002;
    const uint FWP_ACTRL_MATCH_FILTER = 1;

    [StructLayout(LayoutKind.Sequential)] struct DisplayData { public IntPtr name, description; }
    [StructLayout(LayoutKind.Sequential)]
    struct Session { public Guid key; public DisplayData display; public uint flags, txnWait, processId; public IntPtr sid, username; public int kernelMode; }
    [StructLayout(LayoutKind.Sequential)] struct Blob { public uint size; public IntPtr data; }
    [StructLayout(LayoutKind.Sequential)] struct Value { public int type; public ulong v; }
    [StructLayout(LayoutKind.Sequential)] struct Condition { public Guid field; public int match; public Value value; }
    [StructLayout(LayoutKind.Sequential)]
    struct SubLayer { public Guid key; public DisplayData display; public ushort flags; public IntPtr providerKey; public Blob providerData; public ushort weight; }
    [StructLayout(LayoutKind.Sequential)]
    struct Filter
    {
        public Guid key; public DisplayData display; public uint flags; public IntPtr providerKey; public Blob providerData;
        public Guid layer, subLayer; public Value weight; public uint numConditions; public IntPtr conditions;
        public int actionType; public Guid calloutKey; public ulong ctx1, ctx2; public IntPtr reserved; public ulong filterId; public Value effectiveWeight;
    }

    [DllImport("fwpuclnt.dll")] static extern uint FwpmEngineOpen0(string? server, uint authn, IntPtr identity, Session* session, out IntPtr engine);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmEngineClose0(IntPtr engine);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmSubLayerAdd0(IntPtr engine, SubLayer* s, IntPtr sd);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmFilterAdd0(IntPtr engine, Filter* f, IntPtr sd, out ulong id);

    IntPtr _engine;
    readonly Guid _subLayer = Guid.NewGuid();
    readonly List<IntPtr> _allocs = [];
    readonly IntPtr _sdBlob;
    public int FilterCount { get; private set; }

    IntPtr Str(string s) { var p = Marshal.StringToHGlobalUni(s); _allocs.Add(p); return p; }

    public WfpSession(SecurityIdentifier user)
    {
        var s = new Session { key = Guid.NewGuid(), flags = 1 /* FWPM_SESSION_FLAG_DYNAMIC */ };
        s.display.name = Str("Bazaar confined spike");
        Check(FwpmEngineOpen0(null, 10 /* RPC_C_AUTHN_WINNT */, IntPtr.Zero, &s, out _engine), "FwpmEngineOpen0");

        var sl = new SubLayer { key = _subLayer, weight = 0x8000 };
        sl.display.name = Str("Bazaar confined spike sublayer");
        Check(FwpmSubLayerAdd0(_engine, &sl, IntPtr.Zero), "FwpmSubLayerAdd0");

        // The SD names the user SID with FWP_ACTRL_MATCH_FILTER: the filter matches any connection whose token passes this access check.
        var sd = new RawSecurityDescriptor($"D:(A;;0x{FWP_ACTRL_MATCH_FILTER:x};;;{user.Value})");
        var bytes = new byte[sd.BinaryLength]; sd.GetBinaryForm(bytes, 0);
        var data = Marshal.AllocHGlobal(bytes.Length); Marshal.Copy(bytes, 0, data, bytes.Length); _allocs.Add(data);
        var blob = (Blob*)Marshal.AllocHGlobal(sizeof(Blob)); _allocs.Add((IntPtr)blob);
        *blob = new Blob { size = (uint)bytes.Length, data = data };
        _sdBlob = (IntPtr)blob;
    }

    Condition UserCond() => new() { field = CondUserId, match = FWP_MATCH_EQUAL, value = new Value { type = FWP_SECURITY_DESCRIPTOR_TYPE, v = (ulong)_sdBlob } };

    void Add(string name, Guid layer, int action, byte weight, params Condition[] extra)
    {
        var conds = new Condition[1 + extra.Length];
        conds[0] = UserCond();
        extra.CopyTo(conds, 1);
        var mem = Marshal.AllocHGlobal(sizeof(Condition) * conds.Length); _allocs.Add(mem);
        for (var i = 0; i < conds.Length; i++) ((Condition*)mem)[i] = conds[i];
        var f = new Filter
        {
            key = Guid.NewGuid(),
            layer = layer,
            subLayer = _subLayer,
            actionType = action,
            numConditions = (uint)conds.Length,
            conditions = mem,
            weight = new Value { type = FWP_UINT8, v = weight },
        };
        f.display.name = Str(name);
        Check(FwpmFilterAdd0(_engine, &f, IntPtr.Zero, out _), "FwpmFilterAdd0 " + name);
        FilterCount++;
    }

    /// <summary>Blocks every connect and listen for the user, then permits only 127.0.0.1:<paramref name="proxyPort"/>.</summary>
    public void InstallEgressPolicy(ushort proxyPort)
    {
        Add("block connect v4", ConnectV4, FWP_ACTION_BLOCK, 1);
        Add("block connect v6", ConnectV6, FWP_ACTION_BLOCK, 1);
        Add("block listen v4", ListenV4, FWP_ACTION_BLOCK, 1);
        Add("block listen v6", ListenV6, FWP_ACTION_BLOCK, 1);
        Add("permit loopback proxy", ConnectV4, FWP_ACTION_PERMIT, 10,
            new Condition { field = CondRemoteAddr, match = FWP_MATCH_EQUAL, value = new Value { type = FWP_UINT32, v = 0x7F000001 } },
            new Condition { field = CondRemotePort, match = FWP_MATCH_EQUAL, value = new Value { type = FWP_UINT16, v = proxyPort } });
    }

    static void Check(uint rc, string what)
    {
        if (rc != 0) throw new InvalidOperationException($"{what} failed: 0x{rc:X8}" + (rc == 0x80320009 ? " (FWP_E_ACCESS_DENIED? needs elevation)" : ""));
    }

    public void Dispose()
    {
        if (_engine != IntPtr.Zero) { FwpmEngineClose0(_engine); _engine = IntPtr.Zero; } // dynamic session: closing removes every filter
        foreach (var p in _allocs) Marshal.FreeHGlobal(p);
        _allocs.Clear();
    }
}
