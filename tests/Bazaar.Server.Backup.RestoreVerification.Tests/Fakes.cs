using System.Runtime.CompilerServices;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.Backup.RestoreVerification.Tests;

/// <summary>An object store over a list. <see cref="Hashes"/> gives what is stored now for an address; a missing key means the file is gone.</summary>
internal sealed class FakeObjectStore : IRestoredObjectStore
{
    private int _running;
    private int _peak;
    private int _hashCalls;

    public List<StoredObject> Items { get; } = [];

    public Dictionary<string, string> Hashes { get; } = [];

    public bool FailListing { get; set; }

    public int ListCalls { get; private set; }

    public int HashCalls => Volatile.Read(ref _hashCalls);

    public int PeakConcurrency => _peak;

    public TimeSpan HashDelay { get; set; } = TimeSpan.Zero;

    public void Add(string address, string? stored = null, string? location = null)
    {
        Items.Add(new StoredObject(address, location ?? "blobs/" + address));
        Hashes[address] = stored ?? address;
    }

    public async IAsyncEnumerable<StoredObject> ListAsync([EnumeratorCancellation] CancellationToken ct)
    {
        ListCalls++;
        if (FailListing)
        {
            throw new IOException("store offline");
        }

        foreach (var item in Items)
        {
            yield return item;
        }

        await Task.CompletedTask;
    }

    public async ValueTask<string?> HashStoredAsync(StoredObject stored, CancellationToken ct)
    {
        Interlocked.Increment(ref _hashCalls);
        var now = Interlocked.Increment(ref _running);
        int seen;
        while ((seen = Volatile.Read(ref _peak)) < now && Interlocked.CompareExchange(ref _peak, now, seen) != seen)
        {
        }

        try
        {
            if (HashDelay > TimeSpan.Zero)
            {
                await Task.Delay(HashDelay, ct);
            }

            return Hashes.TryGetValue(stored.Address, out var hash) ? hash : null;
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }
}

internal sealed class FakeReferences(params ObjectReference[] references) : IRestoredReferenceSource
{
    public int ListCalls { get; private set; }

    public async IAsyncEnumerable<ObjectReference> ListAsync([EnumeratorCancellation] CancellationToken ct)
    {
        ListCalls++;
        foreach (var reference in references)
        {
            yield return reference;
        }

        await Task.CompletedTask;
    }
}

internal sealed class RecordingAuditLog : IAuditLog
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

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
