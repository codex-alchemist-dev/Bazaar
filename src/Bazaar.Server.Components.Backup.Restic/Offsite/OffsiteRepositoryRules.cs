using System.Globalization;
using Cdax.Backup;

namespace Bazaar.Server.Components.Backup.Offsite;

/// <summary>
/// The rules a restic repository string and its credentials must meet for each offsite backend (doc 33, "Offsite backends [PROPOSED]").
/// <c>restic_s3</c> serves AWS S3 and any S3-compatible store (MinIO, Cloudflare R2, Wasabi); <c>restic_b2</c> serves Backblaze B2 through its native API.
/// Error text names the setting that is wrong and never repeats a repository, a key or a password.
/// </summary>
public static class OffsiteRepositoryRules
{
    /// <summary>
    /// True for a restic <c>local</c> repository (an absolute path, or <c>local:</c> and a path). Either backend kind accepts one as an offline stand-in
    /// (the backup drill and the tests use one); it skips the endpoint and key rules because no network service is involved.
    /// </summary>
    public static bool IsLocal(string repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return repository.StartsWith("local:", StringComparison.Ordinal) || Path.IsPathFullyQualified(repository);
    }

    /// <summary>Throws <see cref="FormatException"/> when the repository string does not fit the backend.</summary>
    public static void ValidateRepository(OffsiteTargetKind kind, string repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (IsLocal(repository))
            return;
        switch (kind)
        {
            case OffsiteTargetKind.ResticS3:
                ValidateS3(repository);
                break;
            case OffsiteTargetKind.ResticB2:
                ValidateB2(repository);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Only restic_s3 and restic_b2 have repository rules.");
        }
    }

    /// <summary>
    /// Throws <see cref="FormatException"/> when a credentials text lacks what the backend needs: a repository password (inline or a file) and the
    /// backend's key pair. Only called when the operator names a credentials reference; with none, restic reads the process environment itself.
    /// </summary>
    public static void ValidateCredentials(OffsiteTargetKind kind, string repository, IReadOnlyDictionary<string, string> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (!environment.ContainsKey("RESTIC_PASSWORD") && !environment.ContainsKey("RESTIC_PASSWORD_FILE"))
            throw new FormatException("The offsite credentials carry no RESTIC_PASSWORD or RESTIC_PASSWORD_FILE.");
        if (IsLocal(repository))
            return;
        var (id, key) = kind == OffsiteTargetKind.ResticB2
            ? ("B2_ACCOUNT_ID", "B2_ACCOUNT_KEY")
            : ("AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY");
        if (!environment.TryGetValue(id, out var idValue) || idValue.Length == 0 || !environment.TryGetValue(key, out var keyValue) || keyValue.Length == 0)
            throw new FormatException($"The offsite credentials for this backend need {id} and {key}.");
    }

    private static void ValidateS3(string repository)
    {
        // restic forms: s3:host/bucket[/prefix] (https assumed), s3:https://host/bucket[/prefix], s3:http://host/bucket[/prefix].
        if (!repository.StartsWith("s3:", StringComparison.Ordinal))
            throw new FormatException("backup.offsite_repository for restic_s3 must start with s3:.");
        var rest = repository["s3:".Length..];
        var plain = rest.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        if (plain)
            rest = rest["http://".Length..];
        else if (rest.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            rest = rest["https://".Length..];
        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0 || slash == rest.Length - 1)
            throw new FormatException("backup.offsite_repository for restic_s3 must be s3:<endpoint>/<bucket>[/<prefix>].");
        var authority = rest[..slash];
        if (authority.Contains('@', StringComparison.Ordinal))
            throw new FormatException("backup.offsite_repository must not carry credentials; use the credentials reference.");
        if (plain && !IsLoopback(authority))
            throw new FormatException("backup.offsite_repository for restic_s3 may use plain http only for a loopback endpoint (a local MinIO).");
    }

    private static void ValidateB2(string repository)
    {
        // restic form: b2:bucketname:path/to/repo
        if (!repository.StartsWith("b2:", StringComparison.Ordinal))
            throw new FormatException("backup.offsite_repository for restic_b2 must start with b2:.");
        var rest = repository["b2:".Length..];
        var colon = rest.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
            throw new FormatException("backup.offsite_repository for restic_b2 must be b2:<bucket>:<path>.");
        if (rest[..colon].Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-')))
            throw new FormatException("The B2 bucket name may hold letters, digits and hyphens only.");
    }

    private static bool IsLoopback(string authority)
    {
        var host = authority;
        if (host.StartsWith('['))
        {
            var close = host.IndexOf(']', StringComparison.Ordinal);
            host = close > 0 ? host[1..close] : host;
        }
        else if (host.Count(c => c == ':') == 1)
        {
            host = host[..host.IndexOf(':', StringComparison.Ordinal)];
        }

        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || (System.Net.IPAddress.TryParse(host, out var ip) && System.Net.IPAddress.IsLoopback(ip));
    }
}
