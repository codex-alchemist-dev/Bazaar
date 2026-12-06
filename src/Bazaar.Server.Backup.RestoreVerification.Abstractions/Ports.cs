namespace Bazaar.Server.Backup.RestoreVerification;

/// <summary>One object in a restored content-addressed store.</summary>
/// <param name="Address">The content address it is stored under: the lower-case hex SHA-256 the object should have.</param>
/// <param name="Location">Where it lives (a path or key). Opaque to the verifier; it is reported, never opened.</param>
public sealed record StoredObject(string Address, string Location);

/// <summary>A reference from the database to an object.</summary>
/// <param name="LogicalId">The logical id (a blob id, a Vault attachment id).</param>
/// <param name="Address">The content address it maps to, or null when there is no mapping.</param>
public sealed record ObjectReference(string LogicalId, string? Address);

/// <summary>The restored content-addressed objects (blobs and the Vault repository). Read only.</summary>
public interface IRestoredObjectStore
{
    /// <summary>Every object in the store.</summary>
    IAsyncEnumerable<StoredObject> ListAsync(CancellationToken ct);

    /// <summary>
    /// The lower-case hex SHA-256 of what is stored now (not of the original upload), or null when the file is missing or unreadable. A
    /// Bazaar blob is verified against the content hash of the stored object; the original-upload hash stays separate metadata.
    /// </summary>
    ValueTask<string?> HashStoredAsync(StoredObject stored, CancellationToken ct);
}

/// <summary>The restored database's references to objects. Read only.</summary>
public interface IRestoredReferenceSource
{
    /// <summary>Every reference the database holds.</summary>
    IAsyncEnumerable<ObjectReference> ListAsync(CancellationToken ct);
}
