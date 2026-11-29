namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>State the attachment rule needs: content-addressed storage.</summary>
public interface IAttachmentState
{
    /// <summary>Stores bytes under their content hash when the hash is absent. Returns true when newly stored.</summary>
    ValueTask<bool> StoreIfAbsentAsync(string contentHash, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken);
}
