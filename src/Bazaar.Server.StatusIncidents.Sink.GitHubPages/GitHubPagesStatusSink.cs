using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents.Sink.GitHubPages;

/// <summary>Where the snapshot goes: one dedicated status repository (doc 77 section 7.3).</summary>
public sealed record GitHubPagesOptions(string Repository, string Branch = "main", string PathPrefix = "", string? ApiBase = null)
{
    /// <summary>The API root without a trailing slash: the configured one, or github.com.</summary>
    public string ApiRoot => (ApiBase ?? GitHubEndpointSettings.DefaultApiBaseAddress.AbsoluteUri).TrimEnd('/');
}

/// <summary>A GitHub failure as a short code (auth, not-found, conflict, rate-limit, http-NNN), never response text.</summary>
public sealed class SinkHttpException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>
/// The contents of one repository, as the sink needs them. The default implementation is <see cref="GitHubContentsHttpClient"/> over an
/// injected <see cref="HttpClient"/>; tests and other transports implement this port. The token is passed per call and never kept.
/// </summary>
public interface IGitHubContentsClient
{
    /// <summary>The git blob id of the file on the branch, or null when it does not exist.</summary>
    ValueTask<string?> GetBlobIdAsync(GitHubPagesOptions target, string path, string token, CancellationToken ct);

    ValueTask PutFileAsync(GitHubPagesOptions target, string path, ReadOnlyMemory<byte> bytes, string? existingBlobId, string message, string token, CancellationToken ct);

    ValueTask<bool> RepositoryReachableAsync(GitHubPagesOptions target, string token, CancellationToken ct);
}

/// <summary>
/// Commits the snapshot to a dedicated status repository as a GitHub App installation (doc 77 section 7.3; GitHub identity is GitHub
/// Apps, CLAUDE.md). The installation token is a short lease from the Identity Service, read for one publish and disposed; the sink
/// holds none, and with no lease source it fails closed. Files whose git blob id already matches are skipped; <c>index.html</c> is
/// committed last. Commit messages carry only the bundle id. The sink reports <see cref="SinkCapabilities.RetainsHistory"/>: removed
/// text stays in git history, so the linter is the real control (doc 77 section 5, layer 4).
/// </summary>
public sealed class GitHubPagesStatusSink(GitHubPagesOptions options, IGitHubContentsClient client, ISinkCredentialLeaser? leaser) : IStatusSink
{
    public const string SinkId = "github-pages";
    private const string _indexPath = "index.html";

    public string Id => SinkId;

    public SinkCapabilities Capabilities { get; } = new(RetainsHistory: true, SupportsDelete: false, SupportsAtomicSwap: false, MaxFileBytes: 1_000_000, MaxFiles: 200);

    public async ValueTask<SinkProbeResult> ProbeAsync(CancellationToken ct)
    {
        if (leaser is null)
        {
            return new SinkProbeResult(false, "no-credential");
        }

        try
        {
            await using var lease = await leaser.LeaseAsync(SinkId, ct).ConfigureAwait(false);
            return await client.RepositoryReachableAsync(options, lease.Secret, ct).ConfigureAwait(false)
                ? new SinkProbeResult(true)
                : new SinkProbeResult(false, "unreachable");
        }
        catch (SinkHttpException e)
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

        if (bundle.Files.Count > Capabilities.MaxFiles || bundle.Files.Any(f => f.Bytes.Length > Capabilities.MaxFileBytes || !SafePath(f.Path)))
        {
            return new SinkPublishResult(false, 0, 0, "bad-bundle");
        }

        var written = 0;
        var skipped = 0;
        try
        {
            // The lease lives for this publish only and is disposed on every path.
            await using var lease = await leaser.LeaseAsync(SinkId, ct).ConfigureAwait(false);
            var ordered = bundle.Files.Where(f => f.Path != _indexPath).Concat(bundle.Files.Where(f => f.Path == _indexPath));
            foreach (var file in ordered)
            {
                var path = options.PathPrefix.Length == 0 ? file.Path : options.PathPrefix.TrimEnd('/') + "/" + file.Path;
                var existing = await client.GetBlobIdAsync(options, path, lease.Secret, ct).ConfigureAwait(false);
                if (existing is not null && string.Equals(existing, GitBlobId(file.Bytes.Span), StringComparison.Ordinal))
                {
                    skipped++;
                    continue;
                }

                await client.PutFileAsync(options, path, file.Bytes, existing, "Update status snapshot " + bundle.BundleId, lease.Secret, ct).ConfigureAwait(false);
                written++;
            }
        }
        catch (SinkHttpException e)
        {
            return new SinkPublishResult(false, written, skipped, e.Code);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return new SinkPublishResult(false, written, skipped, "unreachable");
        }

        return new SinkPublishResult(true, written, skipped);
    }

    /// <summary>The git object id of a blob: SHA-1 over a typed header and the bytes. This is an identifier git defines, not a security use.</summary>
    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "Git blob ids are SHA-1 by definition; used only to skip unchanged files.")]
    public static string GitBlobId(ReadOnlySpan<byte> bytes)
    {
        var header = Encoding.ASCII.GetBytes($"blob {bytes.Length}\0");
        var all = new byte[header.Length + bytes.Length];
        header.CopyTo(all, 0);
        bytes.CopyTo(all.AsSpan(header.Length));
        return Convert.ToHexStringLower(SHA1.HashData(all));
    }

    private static bool SafePath(string path) =>
        path.Length > 0 && !path.StartsWith('/') && !path.Contains('\\', StringComparison.Ordinal) && !path.Split('/').Any(s => s is "" or "." or "..");
}
