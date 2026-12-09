using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Read;
using Cdax.Blob;

namespace Bazaar.Server.Blobs;

/// <summary>No GC links: only the uploader reads. Used when the host has no database.</summary>
public sealed class NoBlobGcLinks : IBlobGcLinks
{
    /// <inheritdoc />
    public ValueTask<IReadOnlyList<BlobGcLink>> FindAsync(string hash, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<BlobGcLink>>([]);
}

/// <summary>
/// Who may download a blob: the uploader, or anyone who can read a GC entry that references it (doc 01 viewer rules, through
/// <see cref="IGcReadAccess"/>). Without a read-access service only the uploader reads (fail closed).
/// </summary>
public sealed class BlobReadAccess(IBlobStore store, IBlobGcLinks links, IGcReadAccess? gcAccess) : IBlobReadAccess
{
    /// <inheritdoc />
    public async ValueTask<bool> CanReadAsync(string hash, GcPrincipal viewer, CancellationToken ct)
    {
        if (await store.IsUploaderAsync(hash, viewer.Id, ct).ConfigureAwait(false)) return true;
        if (gcAccess is null) return false;
        foreach (var link in await links.FindAsync(hash, ct).ConfigureAwait(false))
        {
            var grant = await gcAccess.GetGrantAsync(link.GcId, viewer, ct).ConfigureAwait(false);
            if (grant.Covers(link.Seq)) return true;
        }

        return false;
    }
}
