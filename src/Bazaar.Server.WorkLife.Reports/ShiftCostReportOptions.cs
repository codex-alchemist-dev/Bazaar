using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.WorkLife.Reports;

/// <summary>Settings of the shift cost report, from <c>Bazaar:WorkLifeReports</c>.</summary>
public sealed record ShiftCostReportOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Bazaar:WorkLifeReports";

    /// <summary>Window length when a request names no bounds. <c>DefaultWindowDays</c>, default 14 (the two weeks of doc 09 Phase 0).</summary>
    public int DefaultWindowDays { get; init; } = 14;

    /// <summary>The longest window a request may ask for. <c>MaxWindowDays</c>, default 92.</summary>
    public int MaxWindowDays { get; init; } = 92;

    /// <summary>How much worse than the control a guardrail may be and still count as flat, in percent. <c>GuardrailTolerancePct</c>, default 5.</summary>
    public int GuardrailTolerancePct { get; init; } = 5;

    /// <summary>Reads and checks the options. Throws <see cref="InvalidOperationException"/> for a value out of range.</summary>
    public static ShiftCostReportOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);
        var defaults = new ShiftCostReportOptions();
        var options = new ShiftCostReportOptions
        {
            DefaultWindowDays = ReadInt(section, nameof(DefaultWindowDays), defaults.DefaultWindowDays),
            MaxWindowDays = ReadInt(section, nameof(MaxWindowDays), defaults.MaxWindowDays),
            GuardrailTolerancePct = ReadInt(section, nameof(GuardrailTolerancePct), defaults.GuardrailTolerancePct),
        };

        if (options.DefaultWindowDays < 1 || options.MaxWindowDays < options.DefaultWindowDays)
        {
            throw new InvalidOperationException($"{SectionName}:DefaultWindowDays must be at least 1 and no more than MaxWindowDays.");
        }

        if (options.GuardrailTolerancePct is < 0 or > 100)
        {
            throw new InvalidOperationException($"{SectionName}:GuardrailTolerancePct must be 0 to 100.");
        }

        return options;
    }

    private static int ReadInt(IConfigurationSection section, string key, int fallback) =>
        int.TryParse(section[key], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;
}
