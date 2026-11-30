using Bazaar.Server.Security.Audit;
using Cdax.Core;

namespace Bazaar.Server.Reimport.Tests;

internal sealed class RecordingAuditLog : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        lock (Entries)
        {
            Entries.Add(e);
        }

        return Task.CompletedTask;
    }
}

internal sealed class FakeVerifier(Guid? accepts = null, string reason = "forged") : ISnapshotTokenVerifier
{
    public ValueTask<TokenVerification> VerifyAsync(string token, DateTimeOffset now, CancellationToken ct) =>
        ValueTask.FromResult(accepts is { } id && token == id.ToString("D") ? TokenVerification.Ok(id) : TokenVerification.Rejected(reason));
}

internal sealed class AllowScanner(bool clean = true) : IReimportContentScanner
{
    public ValueTask<ScanVerdict> ScanAsync(ReimportSubmission submission, CancellationToken ct) =>
        ValueTask.FromResult(new ScanVerdict(clean, clean ? null : "secret found"));
}

internal sealed class AllowAllOnBehalf(bool allow = true) : IOnBehalfOfAuthorizer
{
    public ValueTask<bool> MayActForAsync(Principal decidedBy, Principal onBehalfOf, CancellationToken ct) => ValueTask.FromResult(allow);
}

internal sealed class TestSettings : IReimportSettings
{
    public bool CommitCleanFirst { get; set; } = true;

    public int SessionTtlDays { get; set; } = 30;

    public bool AllowOnBehalfOf { get; set; } = true;

    public int MaxConflictsPerSession { get; set; } = 20000;
}

/// <summary>An in-place target over a dictionary of objects. Dates are normalised to yyyy-MM-dd so projection is exercised.</summary>
internal sealed class FakeTarget(string kind = "task") : IReimportTarget
{
    public Dictionary<string, Dictionary<string, string?>> Objects { get; } = [];

    public List<(string Id, Dictionary<string, string?> Fields, Principal Actor, string Via)> Writes { get; } = [];

    public HashSet<string> ReadOnlyIds { get; } = [];

    public string? RefuseWithCode { get; set; }

    public string Kind => kind;

    public TargetWriteMode Mode => TargetWriteMode.InPlaceVersioned;

    public IFieldProjection Projection { get; } = new TrimProjection();

    public IReadOnlySet<ConflictChoice> ConflictChoices { get; } =
        new HashSet<ConflictChoice> { ConflictChoice.TakeTheirs, ConflictChoice.KeepOurs, ConflictChoice.ManualValue };

    public ValueTask<bool> IsWritableAsync(string targetId, CancellationToken ct) => ValueTask.FromResult(!ReadOnlyIds.Contains(targetId));

    public ValueTask<IReadOnlyDictionary<string, string?>> ReadOursAsync(string targetId, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyDictionary<string, string?>>(
            Objects.TryGetValue(targetId, out var o) ? new Dictionary<string, string?>(o, StringComparer.Ordinal) : new Dictionary<string, string?>());

    public ValueTask<WriteResult> ApplyAsync(
        string targetId, IReadOnlyDictionary<string, string?> fields, Principal actor, ReimportAttribution attribution, CancellationToken ct)
    {
        if (RefuseWithCode is { } code)
        {
            return ValueTask.FromResult(WriteResult.Refused(code));
        }

        if (!Objects.TryGetValue(targetId, out var o))
        {
            o = Objects[targetId] = [];
        }

        foreach (var (k, v) in fields)
        {
            o[k] = v;
        }

        Writes.Add((targetId, new Dictionary<string, string?>(fields, StringComparer.Ordinal), actor, attribution.Via));
        return ValueTask.FromResult(WriteResult.Written("v" + Writes.Count));
    }

    /// <summary>Rejects the literal value "NOT-A-NUMBER" in field "n" and trims everything else.</summary>
    private sealed class TrimProjection : IFieldProjection
    {
        public bool TryProject(string field, string? value, out string? projected, out string? reason)
        {
            reason = null;
            projected = value?.Trim();
            if (field == "n" && value == "NOT-A-NUMBER")
            {
                reason = "not a number";
                return false;
            }

            return true;
        }
    }
}

internal static class Harness
{
    public static readonly Principal Owner = Principal.User("owner");
    public static readonly Principal Alice = Principal.User("alice");
    public static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    public static Dictionary<string, string?> F(params (string K, string? V)[] pairs) => pairs.ToDictionary(p => p.K, p => p.V, StringComparer.Ordinal);

    public sealed class Env
    {
        public FakeTarget Task { get; } = new();

        public InMemorySnapshotStore Snapshots { get; } = new();

        public InMemoryReimportSessionStore Sessions { get; } = new();

        public RecordingAuditLog Audit { get; } = new();

        public TestSettings Settings { get; } = new();

        public Guid TokenId { get; } = Guid.NewGuid();

        public FixedTime Clock { get; } = new(Start);

        public ReimportService Service { get; private set; } = null!;

        public void Build(ISnapshotTokenVerifier? verifier = null, IReimportContentScanner? scanner = null, IOnBehalfOfAuthorizer? onBehalf = null, params IReimportTarget[] extraTargets) =>
            Service = new ReimportService(
                [Task, .. extraTargets], Snapshots, Sessions, verifier ?? new FakeVerifier(TokenId), scanner ?? new AllowScanner(),
                onBehalf ?? new AllowAllOnBehalf(), Settings, Audit, Clock);

        public async Task SnapshotAsync(params (string Id, Dictionary<string, string?> Fields)[] items) =>
            await Snapshots.PutAsync(new ReimportSnapshot(
                Guid.NewGuid(), TokenId, "export-run", "run-1", Start, Owner, null,
                [.. items.Select(i => new SnapshotItem(Task.Kind, i.Id, "v0", i.Fields))]), CancellationToken.None);

        public ReimportSubmission Submit(string? token, params (string Id, Dictionary<string, string?> Fields, string? Group)[] records) =>
            new(Alice, token, "sha-1", [.. records.Select(r => new ReimportRecord(Task.Kind, r.Id, r.Fields, r.Group))]);

        public string Token => TokenId.ToString("D");
    }

    public sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
