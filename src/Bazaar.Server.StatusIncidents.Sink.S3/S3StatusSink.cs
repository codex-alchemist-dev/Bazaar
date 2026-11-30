using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents.Sink.S3;

/// <summary>Where the snapshot goes: one bucket of an S3-compatible store (R2, MinIO, S3).</summary>
public sealed record S3Options(string Endpoint, string Bucket, string Region = "us-east-1", string KeyPrefix = "");

/// <summary>A store failure as a short code (auth, not-found, rate-limit, http-NNN), never response text.</summary>
public sealed class S3SinkException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>The object operations the sink needs. The default implementation is <see cref="S3HttpClient"/> over an injected <see cref="HttpClient"/>.</summary>
public interface IS3ObjectClient
{
    /// <summary>The <c>x-amz-meta-sha256</c> of the stored object, or null when it does not exist or carries none.</summary>
    ValueTask<string?> GetStoredSha256Async(S3Options target, string key, S3Credentials credentials, CancellationToken ct);

    ValueTask PutObjectAsync(
        S3Options target, string key, ReadOnlyMemory<byte> bytes, string contentType, string cacheControl, string sha256, S3Credentials credentials, CancellationToken ct);

    ValueTask<bool> BucketReachableAsync(S3Options target, S3Credentials credentials, CancellationToken ct);
}

/// <summary>
/// Puts the snapshot objects into an S3-compatible bucket with <c>Cache-Control: max-age=60</c>, then the index last (doc 77 section 7.3).
/// Objects carry their SHA-256 as metadata, so an unchanged file is skipped (idempotent). The credential is a one-publish lease from the
/// Identity Service (<c>accessKeyId:secretAccessKey</c>), disposed after the publish and never stored; without a lease source the sink fails closed.
/// </summary>
public sealed class S3StatusSink(S3Options options, IS3ObjectClient client, ISinkCredentialLeaser? leaser) : IStatusSink
{
    public const string SinkId = "s3";
    public const string CacheControl = "max-age=60";
    private const string _indexPath = "index.html";

    public string Id => SinkId;

    public SinkCapabilities Capabilities { get; } = new(RetainsHistory: false, SupportsDelete: true, SupportsAtomicSwap: false, MaxFileBytes: 5L * 1024 * 1024, MaxFiles: 1000);

    public async ValueTask<SinkProbeResult> ProbeAsync(CancellationToken ct)
    {
        if (leaser is null)
        {
            return new SinkProbeResult(false, "no-credential");
        }

        try
        {
            await using var lease = await leaser.LeaseAsync(SinkId, ct).ConfigureAwait(false);
            if (S3Credentials.Parse(lease.Secret) is not { } credentials)
            {
                return new SinkProbeResult(false, "bad-credential");
            }

            return await client.BucketReachableAsync(options, credentials, ct).ConfigureAwait(false) ? new SinkProbeResult(true) : new SinkProbeResult(false, "unreachable");
        }
        catch (S3SinkException e)
        {
            return new SinkProbeResult(false, e.Code);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return new SinkProbeResult(false, "unreachable");
        }
    }

    public async ValueTask<SinkPublishResult> PublishAsync(SnapshotBundle bundle, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (leaser is null)
        {
            return new SinkPublishResult(false, 0, 0, "no-credential");
        }

        if (bundle.Files.Count > Capabilities.MaxFiles || bundle.Files.Any(f => f.Bytes.Length > Capabilities.MaxFileBytes || !SafeKey(f.Path)))
        {
            return new SinkPublishResult(false, 0, 0, "bad-bundle");
        }

        var written = 0;
        var skipped = 0;
        try
        {
            await using var lease = await leaser.LeaseAsync(SinkId, ct).ConfigureAwait(false);
            if (S3Credentials.Parse(lease.Secret) is not { } credentials)
            {
                return new SinkPublishResult(false, 0, 0, "bad-credential");
            }

            foreach (var file in bundle.Files.Where(f => f.Path != _indexPath).Concat(bundle.Files.Where(f => f.Path == _indexPath)))
            {
                var key = options.KeyPrefix.Length == 0 ? file.Path : options.KeyPrefix.TrimEnd('/') + "/" + file.Path;
                var stored = await client.GetStoredSha256Async(options, key, credentials, ct).ConfigureAwait(false);
                if (string.Equals(stored, file.Sha256, StringComparison.Ordinal))
                {
                    skipped++;
                    continue;
                }

                await client.PutObjectAsync(options, key, file.Bytes, file.ContentType, CacheControl, file.Sha256, credentials, ct).ConfigureAwait(false);
                written++;
            }
        }
        catch (S3SinkException e)
        {
            return new SinkPublishResult(false, written, skipped, e.Code);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return new SinkPublishResult(false, written, skipped, "unreachable");
        }

        return new SinkPublishResult(true, written, skipped);
    }

    private static bool SafeKey(string path) =>
        path.Length > 0 && !path.StartsWith('/') && !path.Contains('\\', StringComparison.Ordinal) && !path.Split('/').Any(s => s is "" or "." or "..");
}
