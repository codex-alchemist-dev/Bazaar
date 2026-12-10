using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Bazaar.Server.Verification.Confined.Windows;

#pragma warning disable CA1815, CA5392, CS0649

/// <summary>
/// Windows Filtering Platform filters keyed on one user SID (<c>FWPM_CONDITION_ALE_USER_ID</c>). The session is DYNAMIC: every filter lives only as long
/// as the engine handle, so a crashed server leaves no filter behind (and, with the job's kill-on-close, no child either). Filters: block connect and
/// listen for the user on IPv4 and IPv6, then permit connect to 127.0.0.1 and one port when a host proxy is configured (doc 48 section 2.1, spike S-CONFINED).
/// </summary>
internal sealed unsafe class WfpSession : IDisposable
{
    private static readonly Guid _connectV4 = new("c38d57d1-05a7-4c33-904f-7fbceee60e82");
    private static readonly Guid _connectV6 = new("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
    private static readonly Guid _listenV4 = new("88bb5dad-76d7-4227-9c71-df0a3ed7be7e");
    private static readonly Guid _listenV6 = new("7ac9de24-17dd-4814-b4bd-a9fbc95a321b");
    private static readonly Guid _conditionUserId = new("af043a0a-b34d-4f86-979c-c90371af6e66");
    private static readonly Guid _conditionRemoteAddress = new("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
    private static readonly Guid _conditionRemotePort = new("c35a604d-d22b-4e1a-91b4-68f674ee674b");

    private const int _fwpUint8 = 1;
    private const int _fwpUint16 = 2;
    private const int _fwpUint32 = 3;
    private const int _fwpSecurityDescriptorType = 14;
    private const int _fwpMatchEqual = 0;
    private const int _fwpActionBlock = 0x1001;
    private const int _fwpActionPermit = 0x1002;
    private const uint _fwpActrlMatchFilter = 1;

    private readonly Guid _subLayer = Guid.NewGuid();
    private readonly List<nint> _allocations = [];
    private readonly nint _securityDescriptorBlob;
    private nint _engine;

    internal WfpSession(SecurityIdentifier user)
    {
        var session = new Session { Key = Guid.NewGuid(), Flags = 1 /* FWPM_SESSION_FLAG_DYNAMIC */ };
        session.Display.Name = Text("Bazaar confined runner");
        Check(FwpmEngineOpen0(0, 10 /* RPC_C_AUTHN_WINNT */, 0, &session, out _engine), "FwpmEngineOpen0");

        var sublayer = new SubLayer { Key = _subLayer, Weight = 0x8000 };
        sublayer.Display.Name = Text("Bazaar confined runner sublayer");
        Check(FwpmSubLayerAdd0(_engine, &sublayer, 0), "FwpmSubLayerAdd0");

        // The descriptor names the user SID with FWP_ACTRL_MATCH_FILTER: the filter matches any connection whose token passes this access check.
        var descriptor = new RawSecurityDescriptor($"D:(A;;0x{_fwpActrlMatchFilter:x};;;{user.Value})");
        var bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        var data = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, data, bytes.Length);
        _allocations.Add(data);
        var blob = (Blob*)Marshal.AllocHGlobal(sizeof(Blob));
        _allocations.Add((nint)blob);
        *blob = new Blob { Size = (uint)bytes.Length, Data = data };
        _securityDescriptorBlob = (nint)blob;
    }

    /// <summary>How many filters were added.</summary>
    internal int FilterCount { get; private set; }

    /// <summary>Blocks every connect and listen for the user, then permits only 127.0.0.1:<paramref name="proxyPort"/> when it is above zero.</summary>
    internal void InstallEgressPolicy(int proxyPort)
    {
        Add("block connect v4", _connectV4, _fwpActionBlock, 1);
        Add("block connect v6", _connectV6, _fwpActionBlock, 1);
        Add("block listen v4", _listenV4, _fwpActionBlock, 1);
        Add("block listen v6", _listenV6, _fwpActionBlock, 1);
        if (proxyPort > 0)
        {
            Add(
                "permit loopback proxy",
                _connectV4,
                _fwpActionPermit,
                10,
                new Condition { Field = _conditionRemoteAddress, Match = _fwpMatchEqual, Value = new Value { Type = _fwpUint32, Data = 0x7F000001 } },
                new Condition { Field = _conditionRemotePort, Match = _fwpMatchEqual, Value = new Value { Type = _fwpUint16, Data = (ulong)proxyPort } });
        }
    }

    public void Dispose()
    {
        if (_engine != 0)
        {
            _ = FwpmEngineClose0(_engine); // a dynamic session: closing the engine removes every filter
            _engine = 0;
        }

        foreach (var p in _allocations)
        {
            Marshal.FreeHGlobal(p);
        }

        _allocations.Clear();
    }

    private nint Text(string s)
    {
        var p = Marshal.StringToHGlobalUni(s);
        _allocations.Add(p);
        return p;
    }

    private void Add(string name, Guid layer, int action, byte weight, params Condition[] extra)
    {
        var conditions = new Condition[1 + extra.Length];
        conditions[0] = new Condition { Field = _conditionUserId, Match = _fwpMatchEqual, Value = new Value { Type = _fwpSecurityDescriptorType, Data = (ulong)_securityDescriptorBlob } };
        extra.CopyTo(conditions, 1);
        var memory = Marshal.AllocHGlobal(sizeof(Condition) * conditions.Length);
        _allocations.Add(memory);
        for (var i = 0; i < conditions.Length; i++)
        {
            ((Condition*)memory)[i] = conditions[i];
        }

        var filter = new Filter
        {
            Key = Guid.NewGuid(),
            Layer = layer,
            SubLayer = _subLayer,
            ActionType = action,
            NumConditions = (uint)conditions.Length,
            Conditions = memory,
            Weight = new Value { Type = _fwpUint8, Data = weight },
        };
        filter.Display.Name = Text(name);
        Check(FwpmFilterAdd0(_engine, &filter, 0, out _), "FwpmFilterAdd0 " + name);
        FilterCount++;
    }

    private static void Check(uint rc, string what)
    {
        if (rc != 0)
        {
            throw new InvalidOperationException($"{what} failed: 0x{rc:X8}" + (rc == 0x80320009 ? " (access denied: the server needs administrator rights to install the filter)" : string.Empty));
        }
    }

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmEngineOpen0(nint server, uint authentication, nint identity, Session* session, out nint engine);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmEngineClose0(nint engine);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmSubLayerAdd0(nint engine, SubLayer* sublayer, nint descriptor);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmFilterAdd0(nint engine, Filter* filter, nint descriptor, out ulong id);

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayData
    {
        public nint Name;
        public nint Description;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Session
    {
        public Guid Key;
        public DisplayData Display;
        public uint Flags;
        public uint TransactionWait;
        public uint ProcessId;
        public nint Sid;
        public nint UserName;
        public int KernelMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public uint Size;
        public nint Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Value
    {
        public int Type;
        public ulong Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Condition
    {
        public Guid Field;
        public int Match;
        public Value Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SubLayer
    {
        public Guid Key;
        public DisplayData Display;
        public ushort Flags;
        public nint ProviderKey;
        public Blob ProviderData;
        public ushort Weight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Filter
    {
        public Guid Key;
        public DisplayData Display;
        public uint Flags;
        public nint ProviderKey;
        public Blob ProviderData;
        public Guid Layer;
        public Guid SubLayer;
        public Value Weight;
        public uint NumConditions;
        public nint Conditions;
        public int ActionType;
        public Guid CalloutKey;
        public ulong Context1;
        public ulong Context2;
        public nint Reserved;
        public ulong FilterId;
        public Value EffectiveWeight;
    }
}
