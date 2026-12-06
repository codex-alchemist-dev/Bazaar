using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.ArchiveSync.Tests;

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

internal sealed class TestSettings : IArchiveSyncSettings
{
    public int MinTargetsOk { get; set; } = 1;

    public int MaxParallelTargets { get; set; } = 4;

    public bool MirrorDeletions { get; set; }

    public DriftPolicy DriftPolicy { get; set; } = DriftPolicy.Flag;

    public TimeSpan ErasureWindow { get; set; } = TimeSpan.FromDays(30);
}

internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>A concurrency gauge shared by several children.</summary>
internal sealed class Gauge
{
    private int _active;
    private int _peak;

    public int Peak => _peak;

    public void Enter()
    {
        var now = Interlocked.Increment(ref _active);
        int seen;
        do
        {
            seen = _peak;
        }
        while (now > seen && Interlocked.CompareExchange(ref _peak, now, seen) != seen);
    }

    public void Leave() => Interlocked.Decrement(ref _active);
}

/// <summary>A child with scripted behaviour. Snapshots it confirms are kept so listing shows them.</summary>
internal sealed class FakeChild(string id, string kind = "custom", Gauge? gauge = null) : IArchiveObjectTarget
{
    private int _putCount;

    public List<ChildSnapshot> Snapshots { get; } = [];

    public Dictionary<string, string> Objects { get; } = new(StringComparer.Ordinal);

    public List<string> PutKeys { get; } = [];

    public List<string> DeletedKeys { get; } = [];

    public Exception? FailPut { get; set; }

    public Exception? FailList { get; set; }

    public int? FailObjectPutAfter { get; set; }

    public TimeSpan Delay { get; set; }

    public string TargetId => id;

    public string Kind => kind;

    public async Task<ChildSnapshot> PutDirectoryAsync(string localDirectory, IReadOnlyList<string> tags, CancellationToken ct)
    {
        gauge?.Enter();

        try
        {
            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, ct);
            }

            if (FailPut is not null)
            {
                throw FailPut;
            }

            var snapshot = new ChildSnapshot(id + "-snap-" + (Snapshots.Count + 1), DateTimeOffset.UnixEpoch.AddDays(Snapshots.Count + 1), tags);
            Snapshots.Add(snapshot);
            return snapshot;
        }
        finally
        {
            gauge?.Leave();
        }
    }

    public Task<IReadOnlyList<ChildSnapshot>> ListAsync(CancellationToken ct) =>
        FailList is not null ? throw FailList : Task.FromResult<IReadOnlyList<ChildSnapshot>>([.. Snapshots.OrderByDescending(s => s.TakenAt)]);

    public Task<IReadOnlyList<ArchiveObject>> ListObjectsAsync(CancellationToken ct) =>
        FailList is not null
            ? throw FailList
            : Task.FromResult<IReadOnlyList<ArchiveObject>>([.. Objects.Select(kv => new ArchiveObject(kv.Key, kv.Value, 1))]);

    public Task PutObjectAsync(LocalArchiveObject local, CancellationToken ct)
    {
        if (FailObjectPutAfter is { } limit && _putCount >= limit)
        {
            throw new IOException("disk gone");
        }

        _putCount++;
        PutKeys.Add(local.Item.Key);
        Objects[local.Item.Key] = local.Item.Sha256;
        return Task.CompletedTask;
    }

    public Task DeleteObjectAsync(string key, CancellationToken ct)
    {
        DeletedKeys.Add(key);
        Objects.Remove(key);
        return Task.CompletedTask;
    }
}
