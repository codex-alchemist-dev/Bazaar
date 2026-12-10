using System.Text.Json.Serialization;

namespace Bazaar.Server.InstanceBundle;

/// <summary>
/// The manifest of a local instance bundle (docs/design/33-backup-dr-and-export.md, "Local instance bundle" [PROPOSED]). It is the last
/// file written, so a folder without it is not a bundle. It lists every other file with its size and SHA-256, and holds no secret.
/// </summary>
/// <param name="FormatVersion">The bundle format; <see cref="InstanceBundleFormat.Version"/> today.</param>
/// <param name="BundleId">A new id per bundle; the restore log names it.</param>
/// <param name="CreatedAt">When the base set was taken, UTC.</param>
/// <param name="PostgresMajor">The major the base set belongs to. A restore refuses any other.</param>
/// <param name="SystemIdentifier">The cluster's system identifier as recorded in the data volume marker, or null when the marker has none.</param>
/// <param name="Files">Every file in the bundle except the manifest, with forward-slash relative paths.</param>
public sealed record InstanceBundleManifest(
    int FormatVersion,
    string BundleId,
    DateTimeOffset CreatedAt,
    int PostgresMajor,
    string? SystemIdentifier,
    IReadOnlyList<InstanceBundleFile> Files);

/// <summary>One file of a bundle.</summary>
/// <param name="Path">Relative to the bundle folder, with forward slashes.</param>
/// <param name="Sha256">Lower-case hex SHA-256 of the content.</param>
/// <param name="Bytes">Size in bytes.</param>
public sealed record InstanceBundleFile(string Path, string Sha256, long Bytes);

/// <summary>Names the bundle layout shares between the writer and the reader.</summary>
public static class InstanceBundleFormat
{
    /// <summary>The only format version this build writes and reads.</summary>
    public const int Version = 1;

    /// <summary>The manifest file name, in the bundle root.</summary>
    public const string ManifestFileName = "manifest.json";

    /// <summary>The base set folder (a plain <c>pg_basebackup</c> copy).</summary>
    public const string PostgresFolder = "pg";

    /// <summary>The data root files (everything that is not in the database, not derived and not the Vault).</summary>
    public const string DataFolder = "data";

    /// <summary>The boot root files that are ciphertext or references (volume descriptor, configuration). Never the KEK.</summary>
    public const string BootFolder = "boot";

    /// <summary>The Vault, as one <c>git bundle</c> of all refs. Absent when the Vault has no commits.</summary>
    public const string VaultBundleFileName = "vault.bundle";
}

/// <summary>Source-generated JSON for the manifest, so the bundle reader needs no reflection.</summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(InstanceBundleManifest))]
public sealed partial class InstanceBundleJsonContext : JsonSerializerContext;
