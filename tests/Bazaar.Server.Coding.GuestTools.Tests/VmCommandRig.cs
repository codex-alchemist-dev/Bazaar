using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Bazaar.Contracts.Vms;
using Bazaar.Guest.Agent;
using Bazaar.LoopGuard.Abstractions;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Mentions;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.GcPing;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.TeamChat;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmTransport;
using Bazaar.Souls.Abstractions;
using Bazaar.Testing.Kit;

namespace Bazaar.Server.Coding.GuestTools.Tests;

/// <summary>
/// A real guest agent (with its tools socket) on a real host channel, registered in a real channel directory, with the real handler, the real
/// tool dispatcher, the real <c>gc.ping</c> tool and the real agent post sink. Only the GC log writer is a recording fake, so a test asserts the
/// exact GC message the command produced (owner rule: GCs are visual).
/// </summary>
internal sealed class VmCommandRig : IAsyncDisposable
{
    public static readonly TimeSpan Bound = TimeSpan.FromSeconds(20);
    public static readonly Guid AgentId = Guid.Parse("0196a6f0-0000-7000-8000-000000000901");
    public static readonly Guid TeammateId = Guid.Parse("0196a6f0-0000-7000-8000-000000000902");
    public static readonly Guid GcId = Guid.Parse("0196a6f0-0000-7000-8000-000000000903");
    public static readonly Guid VmId = Guid.Parse("0196a6f0-0000-7000-8000-000000000904");
    public static readonly Guid SessionId = Guid.Parse("0196a6f0-0000-7000-8000-000000000905");
    public const string Nonce = "rig-nonce-7f3a";
    private static readonly SoulRef _soul = new(Guid.Parse("0196a6f0-0000-7000-8000-000000000906"), 1);

    private readonly LoopbackListener _listener = new();
    private readonly List<IDisposable> _registrations = [];
    private Task<int> _agentRun = Task.FromResult(0);
    private LoopbackGuestEnd? _end;

    private VmCommandRig(string root, bool pipe)
    {
        Root = root;
        SocketPath = Path.Combine(root, "run", "tools.sock");
        PipeName = pipe ? "bz-gt-" + Guid.NewGuid().ToString("N")[..12] : null;
    }

    public string Root { get; }

    public string SocketPath { get; }

    /// <summary>The named pipe the guest listens on (the Windows guest's endpoint), or null when it uses <see cref="SocketPath"/>.</summary>
    public string? PipeName { get; }

    public GuestChannel Channel { get; private set; } = null!;

    public RecordingLog Log { get; } = new();

    public RecordingAudit Audit { get; } = new();

    public InMemoryAgentStores Stores { get; } = new();

    public InProcessRunningTurnRegistry Turns { get; } = new();

    public CountingTool Shell { get; } = new();

    public GuestChannelDirectory Directory { get; private set; } = null!;

    public VmCommandToolCallHandler Handler { get; private set; } = null!;

    /// <summary>Every byte the host wrote to the guest.</summary>
    public MemoryStream ToGuest { get; } = new();

    /// <summary>Starts the rig; <paramref name="pipe"/> puts the guest on a named pipe (as on a Windows guest) instead of the Unix socket.</summary>
    public static async Task<VmCommandRig> StartAsync(bool pipe = false)
    {
        var rig = new VmCommandRig(System.IO.Directory.CreateTempSubdirectory("bz-gt-").FullName, pipe);
        await rig.OpenAsync();
        return rig;
    }

    /// <summary>Starts a turn of the agent, as the runner registers it, and returns its id.</summary>
    public async Task<Guid> StartTurnAsync(IReadOnlyList<string> allowlist, int stepCap = 40)
    {
        var turnId = await Stores.StartAsync(new TurnStart(AgentId, SessionId, TurnRole.Actor, "test"));
        _registrations.Add(Turns.Register(new RunningTurnInfo(turnId, AgentId, SessionId, "holder", allowlist, 0, stepCap, GcId.ToString("D"), 1, "")));
        return turnId;
    }

    /// <summary>Runs the in-VM command as the image's wrapper would, against this rig's socket or pipe.</summary>
    public async Task<(int Exit, string Stdout, string Stderr)> RunCommandAsync(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await BazaarCommand.RunAsync([.. Endpoint, .. args], stdout, stderr).WaitAsync(Bound);
        return (exit, stdout.ToString().Trim(), stderr.ToString().Trim());
    }

    private string[] Endpoint => PipeName is null ? ["--socket", SocketPath] : ["--pipe", PipeName];

    private async Task OpenAsync()
    {
        var roster = new GcMentionRoster(AgentId, [new GcMentionMember(AgentId, "ada"), new GcMentionMember(TeammateId, "lee")]);
        var sink = new GcAgentPostSink(Log, new PlaintextGcBodyCodec(), new AllowGuard(), new Souls(), new MentionDirectory(roster), new Inbox());
        var ping = new GcPingTool(new TeamChatPoster(new AgentPinger(sink, new MentionDirectory(roster)), new TeamChatOptions()), null);
        var dispatcher = new ToolDispatcher(
            new Registry(("gc.ping", ping), ("shell", Shell), ("memory_store", new CountingTool())),
            new AllowPolicy(),
            new CleanTaint(),
            new NoInFlight(),
            Audit,
            TimeProvider.System);

        var registry = new GuestChannelRegistry();
        Directory = new GuestChannelDirectory(registry, new VmLookup());
        Handler = new VmCommandToolCallHandler(Directory, Turns, Stores, dispatcher, TimeProvider.System, audit: Audit);

        var accept = _listener.AcceptAsync("peer", CancellationToken.None);
        _end = _listener.Connect("peer");
        var options = new GuestAgentOptions
        {
            VmId = VmId.ToString("D"),
            Nonce = Nonce,
            AllowedRoots = [Root],
            HeartbeatInterval = TimeSpan.FromHours(1),
            ToolsSocketPath = PipeName is null ? SocketPath : null,
            ToolsPipeName = PipeName,
        };
        var agent = new GuestAgent(options, new StreamGuestTransport(new TeeStream(_end.FromHost, ToGuest), _end.ToHost));
        _agentRun = Task.Run(() => agent.RunAsync(CancellationToken.None));
        var handshake = new GuestHandshake(VmId.ToString("D"), Nonce);
        Channel = await GuestChannel.OpenAsync(await accept.AsTask().WaitAsync(Bound), handshake, Handler);
        await new GuestChannelRegistrar(registry, new VmLookup()).RegisterOpenedAsync(VmId, AgentId.ToString("D"), handshake, Channel, CancellationToken.None);

        // The agent opens its socket right after its Hello. A pipe needs no wait: the command's connect waits for it.
        var until = DateTime.UtcNow + Bound;
        while (PipeName is null && !File.Exists(SocketPath) && DateTime.UtcNow < until)
            await Task.Delay(20);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var r in _registrations)
            r.Dispose();
        await Channel.DisposeAsync();
        await _agentRun.WaitAsync(Bound);
        await _listener.DisposeAsync();
        try
        {
            System.IO.Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    internal sealed class VmLookup : IAgentVmLookup
    {
        public ValueTask<IReadOnlyList<AgentVmInfo>> ListAsync(Guid agentId, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<AgentVmInfo>>(agentId == AgentId ? [new AgentVmInfo(VmId, GuestOs.Linux, "vm-ada", false)] : []);
    }

    internal sealed class RecordingLog : IGcLogWriter
    {
        public List<AppendRequest> Requests { get; } = [];

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            lock (Requests)
                Requests.Add(request);
            return Task.FromResult(new AppendResult(request.GcId, Requests.Count, Guid.NewGuid(), Duplicate: false, DateTimeOffset.UnixEpoch));
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) => throw new NotSupportedException();
    }

    internal sealed class RecordingAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            lock (Entries)
                Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    internal sealed class CountingTool : ITool
    {
        public int Runs { get; private set; }

        public Task<string> ExecuteAsync(JsonElement args, CancellationToken cancellationToken)
        {
            Runs++;
            return Task.FromResult("""{"ok":true}""");
        }
    }

    private sealed class Registry(params (string Name, ITool Tool)[] tools) : IToolRegistry
    {
        public bool TryGet(string name, [NotNullWhen(true)] out ITool? tool) => tools.ToDictionary(t => t.Name, t => t.Tool).TryGetValue(name, out tool);
    }

    private sealed class AllowPolicy : IToolPolicyEngine
    {
        public PolicyDecision Evaluate(DispatchContext context) => new(PolicyOutcome.Allow, PolicyReason.Autonomous);

        public SessionTaint TaintAfterResult(DispatchContext context, Guid resultId) => context.Taint;
    }

    private sealed class CleanTaint : ISessionTaintStore
    {
        public Task<SessionTaint> LoadAsync(Guid sessionId, CancellationToken cancellationToken) => Task.FromResult(SessionTaint.Clean);

        public Task SaveAsync(Guid sessionId, SessionTaint taint, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NoInFlight : IInFlightCallStore
    {
        public Task<bool> HasUnfinishedAsync(string callKey, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task BeginAsync(string callKey, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task CompleteAsync(string callKey, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class AllowGuard : ILoopGuard
    {
        public GuardVerdict Check(LoopEvent loopEvent) => GuardVerdict.Ok;

        public bool ScoredWakeWithinCap(string agentId) => true;
    }

    private sealed class Souls : ISoulBindings
    {
        public ValueTask<SoulRef?> ResolveAsync(Guid id, CancellationToken cancellationToken) => ValueTask.FromResult<SoulRef?>(id == AgentId ? _soul : null);

        public ValueTask<bool> IsValidStampAsync(Guid id, SoulRef stamp, CancellationToken cancellationToken) => ValueTask.FromResult(id == AgentId && stamp == _soul);
    }

    private sealed class MentionDirectory(GcMentionRoster roster) : IGcMentionDirectory
    {
        public Task<GcMentionRoster> LoadAsync(Guid gcId, CancellationToken ct) => Task.FromResult(roster);
    }

    private sealed class Inbox : IInboxRowWriter
    {
        public Task<int> WriteAsync(IReadOnlyList<Bazaar.Server.Gc.Mentions.InboxRow> rows, CancellationToken ct) => Task.FromResult(rows.Count);

        public Task<int> WriteAsync(System.Data.Common.DbTransaction tx, IReadOnlyList<Bazaar.Server.Gc.Mentions.InboxRow> rows, CancellationToken ct) => Task.FromResult(rows.Count);
    }

    /// <summary>Reads from the inner stream and copies every byte read into a record.</summary>
    private sealed class TeeStream(Stream inner, MemoryStream copy) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var n = await inner.ReadAsync(buffer, cancellationToken);
            lock (copy)
                copy.Write(buffer.Span[..n]);
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
