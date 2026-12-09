using Bazaar.Server.Gateway.Usage;
using Cdax.Settings;

namespace Bazaar.Server.Gateway.Catalogue;

/// <summary>
/// <c>usage.price_stale_days</c> (docs/design/23 Settings table): the age in days after which a price's confirmed-on date no longer
/// counts as verified. Install scope, operator-changed, audited. The name is a literal because the settings doc coverage check reads it
/// from source. The config key <c>Bazaar:Gateway:PriceTable:StaleDays</c> seeds it (<see cref="PriceStaleDays"/>). [PROPOSED default]
/// </summary>
public static class CatalogueSettings
{
    /// <summary>Days a confirmed-on date stays fresh.</summary>
    public static readonly SettingKey<int> PriceStaleDays = new(
        "usage.price_stale_days", Usage.PriceStaleDays.Default, SettingScope.Install, SettingRole.Operator,
        "Days after which a price's confirmed-on date is stale and its cost shows as an estimate instead of verified. Config key Bazaar:Gateway:PriceTable:StaleDays.",
        validate: Check);

    /// <summary>Every catalogue setting.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [PriceStaleDays];

    /// <summary>Null when valid; otherwise the reason.</summary>
    public static string? Check(int value) => value >= 1 ? null : "must be 1 or more.";
}

/// <summary>The catalogue module's contribution to the settings registry (doc 03).</summary>
public sealed class CatalogueSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => CatalogueSettings.All;
}
