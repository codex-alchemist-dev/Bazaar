using Microsoft.Extensions.Options;

namespace Bazaar.Server.Blobs.Http;

/// <summary>
/// Settings of the blob routes (doc 02 WP10). They bind from the same <c>Bazaar:Http</c> section as the HTTP surface, so operator
/// configuration keys do not change. The HTTP rate bucket stays in the HTTP surface (<c>HttpSurfaceOptions</c>).
/// </summary>
public sealed class BlobHttpOptions
{
    /// <summary>Configuration section name (the HTTP surface's section).</summary>
    public const string SectionName = "Bazaar:Http";

    /// <summary>Largest blob the operator may allow (hard ceiling for <see cref="MaxBlobBytes"/>).</summary>
    public const long BlobCeilingBytes = 1024L * 1024 * 1024;

    /// <summary>Directory of the blob store, read by the blob module (<c>Bazaar.Server.Blobs.FileSystem</c>). Operator-set only, never taken from a request. Null means the per-user data folder.</summary>
    public string? BlobRoot { get; set; }

    /// <summary>Largest blob in bytes (<c>gc.blob_max_bytes</c>, default 25 MiB).</summary>
    public long MaxBlobBytes { get; set; } = 26_214_400;

    /// <summary>Largest single chunk in bytes.</summary>
    public long MaxChunkBytes { get; set; } = 4L * 1024 * 1024;

    /// <summary>Unfinished uploads one principal may hold.</summary>
    public int MaxActiveUploadsPerPrincipal { get; set; } = 8;

    /// <summary>Hours after which an unfinished upload is discarded.</summary>
    public int UploadTtlHours { get; set; } = 24;
}

/// <summary>Rejects blob settings that make no sense or exceed the ceilings.</summary>
public sealed class BlobHttpOptionsValidator : IValidateOptions<BlobHttpOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, BlobHttpOptions o)
    {
        var errors = new List<string>();
        if (o.MaxBlobBytes < 1 || o.MaxBlobBytes > BlobHttpOptions.BlobCeilingBytes) errors.Add("MaxBlobBytes must be between 1 and 1 GiB.");
        if (o.MaxChunkBytes < 1 || o.MaxChunkBytes > 16L * 1024 * 1024) errors.Add("MaxChunkBytes must be between 1 and 16 MiB.");
        if (o.MaxActiveUploadsPerPrincipal < 1 || o.UploadTtlHours < 1) errors.Add("Upload limits must be positive.");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
