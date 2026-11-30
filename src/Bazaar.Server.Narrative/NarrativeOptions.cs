using System.Globalization;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Narrative;

/// <summary>
/// The values behind the <c>narrative.*</c> settings (doc 76 section 8.4), read from the <c>Bazaar:Narrative</c> section. Narrative is
/// optional: it is off until the owner turns it on, and the module itself is off by default as well. <c>narrative.model_summaries</c>
/// (model-written text) is OPEN in the doc and is not built, so it has no key here.
/// </summary>
public sealed record NarrativeOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "Bazaar:Narrative";

    /// <summary>Default <c>narrative.queue_max</c>. The doc names the key without a number, so this is an operator setting.</summary>
    public const int DefaultQueueMax = 10_000;

    /// <summary>True when the track records events. Default false (doc 76 section 8.4).</summary>
    public bool Enabled { get; init; }

    /// <summary>The most events waiting to be written. A full queue drops the oldest and counts it; it never blocks the caller.</summary>
    public int QueueMax { get; init; } = DefaultQueueMax;

    /// <summary>Days a line is kept. 0 is unlimited (the default); shortening it is audited.</summary>
    public int RetentionDays { get; init; }

    /// <summary>Reads the section, applying defaults and floors.</summary>
    public static NarrativeOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);
        return new NarrativeOptions
        {
            Enabled = bool.TryParse(section["Enabled"], out var enabled) && enabled,
            QueueMax = Read(section["QueueMax"], DefaultQueueMax, 1),
            RetentionDays = Read(section["RetentionDays"], 0, 0),
        };
    }

    private static int Read(string? text, int fallback, int floor) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? Math.Max(value, floor) : fallback;
}

/// <summary>The narrative module's keys (doc 76 section 8.4). All install scope.</summary>
public static class NarrativeSettings
{
    /// <summary>Whether the track records events.</summary>
    public static readonly SettingKey<bool> Enabled = new(
        "narrative.enabled", false, SettingScope.Install, SettingRole.Owner,
        "Record the readable why-did-this-change track. Off until the owner turns it on; the audit log is unaffected either way.");

    /// <summary>Days a line is kept; 0 keeps it for ever.</summary>
    public static readonly SettingKey<int> RetentionDays = new(
        "narrative.retention_days", 0, SettingScope.Install, SettingRole.Operator,
        "Days a narrative line is kept. 0 means no limit. Shortening it is audited.",
        validate: value => value < 0 ? "must be 0 (no limit) or more." : null);

    /// <summary>The longest write queue.</summary>
    public static readonly SettingKey<int> QueueMax = new(
        "narrative.queue_max", NarrativeOptions.DefaultQueueMax, SettingScope.Install, SettingRole.Operator,
        "Most narrative events waiting to be written. When the queue is full the oldest are dropped and counted; callers never wait.",
        validate: value => value < 1 ? "must be at least 1." : null);

    /// <summary>Every key of the module.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [Enabled, RetentionDays, QueueMax];
}

/// <summary>The narrative module's contribution to the settings registry (doc 03).</summary>
public sealed class NarrativeSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => NarrativeSettings.All;
}
