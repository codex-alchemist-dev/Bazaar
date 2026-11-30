namespace Bazaar.Server.StatusIncidents.Abstractions;

/// <summary>One file of a snapshot bundle. <paramref name="Sha256"/> is lower-case hex of <paramref name="Bytes"/>.</summary>
public sealed record SnapshotFile(string Path, ReadOnlyMemory<byte> Bytes, string ContentType, string Sha256);

/// <summary>The static files rendered for one publish (doc 77 section 7.1).</summary>
public sealed record SnapshotBundle(string BundleId, DateTimeOffset GeneratedAt, DateTimeOffset ValidUntil, IReadOnlyList<SnapshotFile> Files);

/// <summary>What a sink can do. <paramref name="RetainsHistory"/> marks a sink such as GitHub Pages, where removed text stays in history.</summary>
public sealed record SinkCapabilities(bool RetainsHistory, bool SupportsDelete, bool SupportsAtomicSwap, long MaxFileBytes, int MaxFiles);

/// <summary>Result of a probe (no writes). <paramref name="ErrorCode"/> is a short code, never exception text.</summary>
public sealed record SinkProbeResult(bool Ok, string? ErrorCode = null);

/// <summary>Result of a publish. Idempotent by bundle id; unchanged files (same hash) are skipped.</summary>
public sealed record SinkPublishResult(bool Succeeded, int FilesWritten, int FilesSkipped, string? ErrorCode = null);

/// <summary>A static-host target (doc 77 section 7.3). A sink never receives an internal object, only the bundle.</summary>
public interface IStatusSink
{
    /// <summary>For example <c>filesystem</c> or <c>github-pages</c>. Setting <c>statusincidents.sink.&lt;id&gt;.enabled</c> turns it on.</summary>
    string Id { get; }

    SinkCapabilities Capabilities { get; }

    ValueTask<SinkProbeResult> ProbeAsync(CancellationToken ct);

    ValueTask<SinkPublishResult> PublishAsync(SnapshotBundle bundle, CancellationToken ct);
}

/// <summary>
/// A short lease of a sink credential from the Identity Service (doc 14). The holder reads <see cref="Secret"/> for one publish and
/// disposes the lease; the module never stores it.
/// </summary>
public interface ISinkCredentialLease : IAsyncDisposable
{
    string Secret { get; }
}

/// <summary>Leases a sink credential per publish. A sink with no lease source fails closed.</summary>
public interface ISinkCredentialLeaser
{
    ValueTask<ISinkCredentialLease> LeaseAsync(string sinkId, CancellationToken ct);
}
