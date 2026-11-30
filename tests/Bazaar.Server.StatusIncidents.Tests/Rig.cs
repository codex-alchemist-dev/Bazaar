using System.Security.Cryptography;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.StatusIncidents.Tests;

internal sealed class MutableOptions(StatusIncidentsOptions initial) : IStatusOptionsProvider
{
    public StatusIncidentsOptions Current { get; set; } = initial;
}

internal sealed class FakeAudit : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public bool Fail { get; set; }

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        if (Fail)
        {
            throw new InvalidOperationException("audit down");
        }

        Entries.Add(e);
        return Task.CompletedTask;
    }
}

internal sealed class FakeCaps : IStatusCapabilityChecker
{
    public HashSet<(string Actor, string Cap)> Grants { get; } = [];

    public void Grant(Principal who, params string[] caps)
    {
        foreach (var c in caps)
        {
            Grants.Add((who.ToString(), c));
        }
    }

    public ValueTask<bool> HasAsync(Principal actor, string capability, CancellationToken ct) =>
        ValueTask.FromResult(Grants.Contains((actor.ToString(), capability)));
}

internal sealed class FakeGate : IPublishApprovalGate
{
    public ApprovalOutcome Outcome { get; set; } = ApprovalOutcome.Approved;

    public Principal? ApprovedBy { get; set; } = Principal.User("owner");

    public int Calls { get; private set; }

    public ValueTask<PublishApprovalDecision> RequestAsync(PublishApprovalRequest request, CancellationToken ct)
    {
        Calls++;
        return ValueTask.FromResult(new PublishApprovalDecision(Outcome, Outcome == ApprovalOutcome.Approved ? ApprovedBy : null));
    }
}

internal sealed class FakeSignals : IPublicStatusSource
{
    public List<ComponentSignal> Signals { get; } = [];

    public ValueTask<IReadOnlyList<ComponentSignal>> ReadSignalsAsync(CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<ComponentSignal>>([.. Signals]);
}

internal sealed class HmacSigner : ISnapshotSigner
{
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    public ValueTask<SnapshotSignature> SignAsync(ReadOnlyMemory<byte> canonicalJson, CancellationToken ct) =>
        ValueTask.FromResult(new SnapshotSignature("test-key-1", "hmac-sha256-test", HMACSHA256.HashData(_key, canonicalJson.Span)));

    public ValueTask<ReadOnlyMemory<byte>> PublicKeyDocumentAsync(CancellationToken ct) =>
        ValueTask.FromResult<ReadOnlyMemory<byte>>("""{"keyId":"test-key-1"}"""u8.ToArray());

    public bool Verify(ReadOnlySpan<byte> json, byte[] signature) => CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(_key, json), signature);
}

internal sealed class SwitchSigner : ISnapshotSigner
{
    public ISnapshotSigner Inner { get; set; } = new UnavailableSnapshotSigner();

    public ValueTask<SnapshotSignature> SignAsync(ReadOnlyMemory<byte> canonicalJson, CancellationToken ct) => Inner.SignAsync(canonicalJson, ct);

    public ValueTask<ReadOnlyMemory<byte>> PublicKeyDocumentAsync(CancellationToken ct) => Inner.PublicKeyDocumentAsync(ct);
}

internal sealed class RecordingSink(string id) : IStatusSink
{
    public string Id { get; } = id;

    public SinkCapabilities Capabilities { get; } = new(false, true, false, 1_000_000, 100);

    public List<SnapshotBundle> Bundles { get; } = [];

    public bool Fail { get; set; }

    public int Attempts { get; private set; }

    public ValueTask<SinkProbeResult> ProbeAsync(CancellationToken ct) => ValueTask.FromResult(new SinkProbeResult(true));

    public ValueTask<SinkPublishResult> PublishAsync(SnapshotBundle bundle, CancellationToken ct)
    {
        Attempts++;
        if (Fail)
        {
            return ValueTask.FromResult(new SinkPublishResult(false, 0, 0, "down"));
        }

        Bundles.Add(bundle);
        return ValueTask.FromResult(new SinkPublishResult(true, bundle.Files.Count, 0));
    }
}

/// <summary>A fully wired module with fakes at every port (no Postgres, no network).</summary>
internal sealed class Rig
{
    public static readonly Principal Owner = Principal.User("owner");
    public static readonly Principal Staff = Principal.User("staff");
    public static readonly Principal Drafter = Principal.User("drafter");
    public static readonly Principal AgentP = Principal.Agent("zorblax");

    public Rig(bool startEnabled = true)
    {
        Clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        Options = new MutableOptions(new StatusIncidentsOptions
        {
            Enabled = startEnabled,
            SignEnabled = false,
            EnabledSinks = new HashSet<string>(["a", "b"], StringComparer.Ordinal),
        });
        Deny = new StaticDenySetSource(new Dictionary<string, IReadOnlyList<string>>
        {
            [LintRules.AgentName] = ["Zorblax", "Quixote"],
            [LintRules.MemberName] = ["Ada Lovelace"],
            [LintRules.ContainerName] = ["Project Phoenix"],
            [LintRules.InternalId] = ["kodo.messaging.probe", "vm-7731"],
        });
        Linter = new PublicTextLinter(Deny, Options);
        Aggregator = new ComponentAggregator(Components, Incidents, Options, Clock, Signals);
        Builder = new SnapshotBuilder(Components, Incidents, Aggregator, Options, Clock);
        Publisher = new SnapshotPublisher(Builder, Linter, Signer, [SinkA, SinkB], Snapshots, Options, new StatusAudit(Audit, Clock), Clock);
        Service = new IncidentService(Incidents, Components, Linter, Options, Caps, Gate, new StatusAudit(Audit, Clock), Clock, Publisher);
        Caps.Grant(Owner, StatusCapabilities.IncidentPublish, StatusCapabilities.IncidentDraft, StatusCapabilities.ComponentManage);
        Caps.Grant(Staff, StatusCapabilities.IncidentPublish);
        Caps.Grant(Drafter, StatusCapabilities.IncidentDraft);
    }

    public FakeTimeProvider Clock { get; }

    public MutableOptions Options { get; }

    public InMemoryStatusComponentStore Components { get; } = new();

    public InMemoryStatusIncidentStore Incidents { get; } = new();

    public InMemoryStatusSnapshotStore Snapshots { get; } = new();

    public FakeAudit Audit { get; } = new();

    public FakeCaps Caps { get; } = new();

    public FakeGate Gate { get; } = new();

    public FakeSignals Signals { get; } = new();

    public SwitchSigner Signer { get; } = new();

    public RecordingSink SinkA { get; } = new("a");

    public RecordingSink SinkB { get; } = new("b");

    public StaticDenySetSource Deny { get; }

    public PublicTextLinter Linter { get; }

    public ComponentAggregator Aggregator { get; private set; }

    public SnapshotBuilder Builder { get; }

    public SnapshotPublisher Publisher { get; }

    public IncidentService Service { get; }

    public async Task SeedComponentsAsync()
    {
        foreach (var c in DefaultStatusComponents.All)
        {
            var sources = c.Id switch
            {
                "core-service" => [new ComponentSource(c.Id, ComponentSourceKinds.KodoCategory, "Core")],
                "messaging" => [new ComponentSource(c.Id, ComponentSourceKinds.KodoCategory, "Messaging")],
                _ => Array.Empty<ComponentSource>(),
            };
            await Components.UpsertComponentAsync(c, sources, CancellationToken.None);
        }
    }

    public void Signal(string category, SignalState state) =>
        Signals.Signals.Add(new ComponentSignal(ComponentSourceKinds.KodoCategory, category, state, Clock.GetUtcNow()));

    public void SetSignal(string category, SignalState state)
    {
        Signals.Signals.RemoveAll(s => s.SourceRef == category);
        Signal(category, state);
    }

    public async Task<StatusIncident> PublishedIncidentAsync(string title = "Delays", string message = "We are looking into delays.")
    {
        var created = await Service.CreateDraftAsync(new NewIncident(title, IncidentImpact.Minor, ["messaging"], message), Staff, CancellationToken.None);
        Assert.True(created.IsOk, created.Outcome.ToString());
        var published = await Service.PublishAsync(created.Incident!.Id, Staff, CancellationToken.None);
        Assert.True(published.IsOk, published.Outcome.ToString());
        return published.Incident!;
    }
}
