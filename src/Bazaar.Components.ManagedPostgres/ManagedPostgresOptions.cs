using Bazaar.Components.ManagedPostgres.Bundle;

namespace Bazaar.Components.ManagedPostgres;

/// <summary>How Bazaar.Server reaches PostgreSQL (packaging note, section 2).</summary>
public enum DatabaseMode
{
    /// <summary>The host runs a private PostgreSQL from the bundled binaries as a child process.</summary>
    Managed,

    /// <summary>The host connects to the server named by DatabaseConnectionReference.</summary>
    External,
}

/// <summary>Options for the managed PostgreSQL component, bound from the <c>Bazaar:Database</c> section.</summary>
public sealed class ManagedPostgresOptions
{
    public const string SectionName = "Bazaar:Database";

    /// <summary>Safe default: External keeps today's behaviour until the installer chooses Managed.</summary>
    public DatabaseMode Mode { get; set; } = DatabaseMode.External;

    /// <summary>The install's pg folder, containing one folder per major. Required in Managed mode.</summary>
    public string BundleRoot { get; set; } = string.Empty;

    /// <summary>The Bazaar data root. The cluster lives under it. Required in Managed mode.</summary>
    public string DataRoot { get; set; } = string.Empty;

    /// <summary>PostgreSQL major to run. Must be a supported major (see <see cref="BundleLayout.SupportedMajors"/>).</summary>
    public int Major { get; set; } = BundleLayout.DefaultMajor;

    public int Port { get; set; } = 54320;

    public string ListenAddress { get; set; } = "127.0.0.1";

    /// <summary>The owner role: the cluster superuser. Migrations, extensions and cluster maintenance use it (doc 42 section 6.4).</summary>
    public string SuperuserName { get; set; } = "bazaar_admin";

    /// <summary>
    /// The application role the serving host connects as (doc 42 section 6.4). A plain login with no superuser, create-database, create-role,
    /// replication or row-security bypass right. Created by <c>storage bootstrap</c> as a member of <c>bazaar_app</c>, the group the migrations grant to.
    /// </summary>
    public string ApplicationRoleName { get; set; } = "bazaar_host";

    /// <summary>
    /// Extra settings for the managed cluster's server (<c>Bazaar:Database:ServerSettings:archive_mode</c> and so on). Only the write-ahead log
    /// archive names are accepted (doc 33, "Live WAL archive" [PROPOSED]). Empty by default, so a fresh install archives nothing.
    /// </summary>
    public Dictionary<string, string> ServerSettings { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Scheduled logical dumps of the managed cluster.</summary>
    public ManagedPostgresBackupOptions Backup { get; set; } = new();

    /// <summary>Where the superuser password is kept. Empty means <c>DataRoot/secrets/managed-postgres-superuser</c>.</summary>
    public string PasswordStorePath { get; set; } = string.Empty;

    /// <summary>The password file path after the default is applied.</summary>
    public string ResolvedPasswordStorePath =>
        string.IsNullOrWhiteSpace(PasswordStorePath)
            ? Path.Combine(DataRoot, "secrets", "managed-postgres-superuser")
            : PasswordStorePath;
}
