using Bazaar.Server.Gc.Members;

namespace Bazaar.Server.GcMetadata.Tests;

/// <summary>An in-memory <see cref="IGcAccessRequestStore"/> with the same status rules as the Postgres one.</summary>
internal sealed class InMemoryAccessRequestStore : IGcAccessRequestStore
{
    public readonly List<GcAccessRequestRecord> Rows = [];

    public Task<Guid> CreateAsync(Guid gcId, Guid requester, CancellationToken ct)
    {
        var row = new GcAccessRequestRecord(Guid.NewGuid(), gcId, requester, GcAccessStatus.Pending, DateTimeOffset.UnixEpoch);
        Rows.Add(row);
        return Task.FromResult(row.Id);
    }

    public Task<IReadOnlyList<GcAccessRequestRecord>> ListPendingAsync(Guid gcId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<GcAccessRequestRecord>>(Rows.Where(r => r.GcId == gcId && r.Status == GcAccessStatus.Pending).ToList());

    public Task<IReadOnlyList<GcAccessRequestRecord>> ListAsync(Guid gcId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<GcAccessRequestRecord>>(Rows.Where(r => r.GcId == gcId).ToList());

    public Task<GcAccessRequestRecord?> GetAsync(Guid requestId, CancellationToken ct) =>
        Task.FromResult(Rows.FirstOrDefault(r => r.Id == requestId));

    public Task<bool> ResolveAsync(Guid requestId, GcAccessDecision decision, Guid decidedBy, DateTimeOffset at, CancellationToken ct)
    {
        var i = Rows.FindIndex(r => r.Id == requestId && r.Status == GcAccessStatus.Pending);
        if (i < 0)
            return Task.FromResult(false);
        Rows[i] = Rows[i] with { Status = decision == GcAccessDecision.Approved ? GcAccessStatus.Approved : GcAccessStatus.Denied, DecidedBy = decidedBy, DecidedAt = at };
        return Task.FromResult(true);
    }

    public Task SetDecidedSeqAsync(Guid requestId, long seq, CancellationToken ct)
    {
        var i = Rows.FindIndex(r => r.Id == requestId);
        Rows[i] = Rows[i] with { DecidedSeq = seq };
        return Task.CompletedTask;
    }

    public Task<bool> RevokeAsync(Guid requestId, Guid revokedBy, DateTimeOffset at, CancellationToken ct)
    {
        var i = Rows.FindIndex(r => r.Id == requestId && r.Status == GcAccessStatus.Approved);
        if (i < 0)
            return Task.FromResult(false);
        Rows[i] = Rows[i] with { Status = GcAccessStatus.Revoked };
        return Task.FromResult(true);
    }
}
