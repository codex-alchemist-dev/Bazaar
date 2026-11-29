namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>State the GC message rule needs: write-id claims and the per-GC append log.</summary>
public interface IGcAppendState
{
    /// <summary>Atomically claims a write id. Returns false when the id was already claimed.</summary>
    ValueTask<bool> TryClaimWriteAsync(Guid writeId, CancellationToken cancellationToken);

    /// <summary>Appends a message to a GC and returns its server sequence (1, 2, ... per GC, gapless).</summary>
    ValueTask<long> AppendAsync(string gcId, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken);
}
