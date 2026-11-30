using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.ExportFramework;

/// <summary>
/// The values behind the <c>export.*</c> settings (doc 76 section 5.5), read from the <c>Bazaar:ExportFramework</c> section. Every
/// value is clamped to its floor, so a bad or hostile configuration can only tighten, never loosen below the floor.
/// </summary>
public sealed record ExportFrameworkOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "Bazaar:ExportFramework";

    /// <summary>Default <c>export.max_run_bytes</c>: 10 GiB.</summary>
    public const long DefaultMaxRunBytes = 10L * 1024 * 1024 * 1024;

    /// <summary>Default <c>export.retention_hours</c>.</summary>
    public const int DefaultRetentionHours = 24;

    /// <summary>Floor of <c>export.retention_hours</c>.</summary>
    public const int MinRetentionHours = 1;

    /// <summary>Default <c>export.outbound_max_expansion_ratio</c>.</summary>
    public const int DefaultMaxExpansionRatio = 100;

    /// <summary>Floor of <c>export.outbound_max_expansion_ratio</c>.</summary>
    public const int MinMaxExpansionRatio = 10;

    /// <summary>Default <c>export.round_trip_token_ttl_days</c>.</summary>
    public const int DefaultTokenTtlDays = 90;

    /// <summary>Floor of <c>export.round_trip_token_ttl_days</c>.</summary>
    public const int MinTokenTtlDays = 1;

    /// <summary>Default <c>export.outbound_max_entries</c>. Doc 76 names an entry-count check but no number, so this is an operator setting.</summary>
    public const int DefaultMaxEntries = 100_000;

    /// <summary>The most bytes one run may write.</summary>
    public long MaxRunBytes { get; init; } = DefaultMaxRunBytes;

    /// <summary>Hours a finished run's files are kept.</summary>
    public int RetentionHours { get; init; } = DefaultRetentionHours;

    /// <summary>The largest allowed ratio of expanded to archive bytes in an output archive.</summary>
    public int OutboundMaxExpansionRatio { get; init; } = DefaultMaxExpansionRatio;

    /// <summary>The most entries an output archive may hold.</summary>
    public int OutboundMaxEntries { get; init; } = DefaultMaxEntries;

    /// <summary>Days a round-trip token stays valid.</summary>
    public int RoundTripTokenTtlDays { get; init; } = DefaultTokenTtlDays;

    /// <summary>The directory the file store uses. Empty means a folder under the system temp path.</summary>
    public string StoragePath { get; init; } = string.Empty;

    /// <summary>Reads the section, applying defaults and floors.</summary>
    public static ExportFrameworkOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);
        return new ExportFrameworkOptions
        {
            MaxRunBytes = Long(section["MaxRunBytes"], DefaultMaxRunBytes, 1),
            RetentionHours = Int(section["RetentionHours"], DefaultRetentionHours, MinRetentionHours),
            OutboundMaxExpansionRatio = Int(section["OutboundMaxExpansionRatio"], DefaultMaxExpansionRatio, MinMaxExpansionRatio),
            OutboundMaxEntries = Int(section["OutboundMaxEntries"], DefaultMaxEntries, 1),
            RoundTripTokenTtlDays = Int(section["RoundTripTokenTtlDays"], DefaultTokenTtlDays, MinTokenTtlDays),
            StoragePath = section["StoragePath"] ?? string.Empty,
        };
    }

    private static long Long(string? text, long fallback, long floor)
    {
        if (!long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value))
        {
            return fallback;
        }

        return Math.Max(value, floor);
    }

    private static int Int(string? text, int fallback, int floor) => (int)Math.Min(Long(text, fallback, floor), int.MaxValue);
}
