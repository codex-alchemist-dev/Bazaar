using Cdax.Core;
using Cdax.Database;
using Cdax.Database.Postgres;
using Npgsql;

namespace Bazaar.Server.Data.Migrations;

/// <summary>
/// Values migrations read at apply time through <c>current_setting('bazaar.*')</c>. Fixed once the first migration ran;
/// a different value on a later run is refused (doc 04).
/// </summary>
/// <param name="PartitionCount">Hash partitions for the GC log tables (<c>gc.partition_count</c>, default 16 from spike S3).</param>
public sealed record BazaarMigrationOptions(int PartitionCount = 16);

/// <summary>
/// Bazaar's migration runner: the Postgres provider's <see cref="PostgresMigrationRunner"/> configured with Bazaar's names
/// (<c>schema_migrations</c>, the <c>bazaar.</c> session settings, <c>schema_setting</c>'s <c>gc.partition_count</c>, the legacy
/// <c>provider</c> column) and the component graph's namespace order. The planning and apply logic live in the Database and Postgres modules.
/// </summary>
public sealed class MigrationRunner : IMigrationRunner
{
    /// <summary>The shared namespace.</summary>
    public const string Common = BazaarMigrationNamespaces.Common;

    /// <summary>Advisory-lock key for the migration run. Distinct from the instance lock (doc 03).</summary>
    private const long _lockKey = 0x42415A4D49475231; // "BAZMIGR1"

    private readonly NpgsqlDataSource _dataSource;
    private readonly BazaarMigrationOptions _options;
    private readonly List<ComponentManifest> _components;
    private readonly Func<ComponentManifest, bool>? _isEnabled;

    /// <summary>Creates a runner. <paramref name="components"/> orders the component namespaces; <paramref name="isEnabled"/> (null: all on) leaves the files of a switched-off component unapplied.</summary>
    public MigrationRunner(
        NpgsqlDataSource dataSource,
        BazaarMigrationOptions? options = null,
        IEnumerable<ComponentManifest>? components = null,
        Func<ComponentManifest, bool>? isEnabled = null)
    {
        _dataSource = dataSource;
        _options = options ?? new BazaarMigrationOptions();
        _components = [.. components ?? []];
        _isEnabled = isEnabled;
    }

    /// <inheritdoc />
    public Task<MigrationResult> MigrateAsync(IMigrationSource source, string provider, CancellationToken ct = default) =>
        Inner().MigrateAsync(source, provider, ct);

    /// <inheritdoc />
    public Task<SchemaState> GetStateAsync(IMigrationSource source, string provider, CancellationToken ct = default) =>
        Inner().GetStateAsync(source, provider, ct);

    /// <inheritdoc />
    public Task EnsureCurrentAsync(IMigrationSource source, string provider, CancellationToken ct = default) =>
        Inner().EnsureCurrentAsync(source, provider, ct);

    /// <summary>
    /// The files this run applies, in apply order, for the given host provider. Pure: needs no database, so tests can check discovery and
    /// ordering on their own.
    /// </summary>
    public static IReadOnlyList<MigrationFile> Plan(
        IMigrationSource source, string provider, IEnumerable<ComponentManifest> components, Func<ComponentManifest, bool>? isEnabled = null)
    {
        var list = components.ToList();
        return MigrationPlanner.Plan(source, provider, BazaarMigrationNamespaces.ProviderFolders, BazaarMigrationNamespaces.ComponentNamespaces(list), Skipped(list, isEnabled));
    }

    private PostgresMigrationRunner Inner() => new(
        _dataSource,
        new MigrationOptions
        {
            Settings = new Dictionary<string, string> { ["partition_count"] = _options.PartitionCount.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            FixedSettings = ["partition_count"],
        },
        new PostgresMigrationOptions
        {
            HistoryTable = "schema_migrations",
            AdvisoryLockKey = _lockKey,
            SessionSettingPrefix = "bazaar.",
            FixedSettingsTable = "schema_setting",
            FixedSettingKeys = new Dictionary<string, string> { ["partition_count"] = "gc.partition_count" },
            WriteLegacyProviderColumn = true,
        },
        BazaarMigrationNamespaces.ComponentNamespaces(_components),
        BazaarMigrationNamespaces.ProviderFolders,
        Skipped(_components, _isEnabled));

    /// <summary>Migration namespaces of components that are switched off (docs/design/BAZAAR-COMPONENTS.md section 3): their files are not applied.</summary>
    private static HashSet<string> Skipped(IEnumerable<ComponentManifest> components, Func<ComponentManifest, bool>? isEnabled) =>
        isEnabled is null
            ? []
            : new HashSet<string>(components.Where(c => !isEnabled(c)).Select(c => c.MigrationNamespace), StringComparer.Ordinal);
}
