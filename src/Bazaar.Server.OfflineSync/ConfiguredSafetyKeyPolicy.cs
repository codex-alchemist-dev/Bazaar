using Bazaar.Server.OfflineSync.Rules;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.OfflineSync;

/// <summary>
/// The shipped <see cref="ISafetyKeyPolicy"/> (doc 56 section 5 item 5; PROPOSED, owner pending). A preference key is safety-relevant when
/// it matches a pattern: an exact key, or a prefix ending in <c>*</c>. The shipped floor is <see cref="DefaultPatterns"/>; the operator
/// setting <c>Bazaar:OfflineSync:SafetyKeys</c> (a list) can add patterns and never removes one, so a setting may tighten the policy and
/// never loosen it. A conflicting change to a matching key is held for review instead of applied.
/// </summary>
public sealed class ConfiguredSafetyKeyPolicy : ISafetyKeyPolicy
{
    /// <summary>The configuration section holding the extra patterns.</summary>
    public const string SettingKey = "Bazaar:OfflineSync:SafetyKeys";

    /// <summary>The floor: notification rules, security and privacy preferences.</summary>
    public static IReadOnlyList<string> DefaultPatterns { get; } = ["notifications.*", "security.*", "privacy.*"];

    private readonly string[] _patterns;

    /// <summary>Creates the policy from the floor plus <paramref name="extra"/>.</summary>
    /// <param name="extra">Operator patterns to add; blank entries are ignored.</param>
    public ConfiguredSafetyKeyPolicy(IEnumerable<string>? extra = null)
    {
        _patterns = [.. DefaultPatterns.Concat(extra ?? []).Where(static p => !string.IsNullOrWhiteSpace(p)).Select(static p => p.Trim()).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Creates the policy from the operator setting.</summary>
    /// <param name="configuration">The host configuration.</param>
    /// <returns>The policy.</returns>
    public static ConfiguredSafetyKeyPolicy From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new ConfiguredSafetyKeyPolicy(configuration.GetSection(SettingKey).GetChildren().Select(static c => c.Value).OfType<string>());
    }

    /// <inheritdoc />
    public bool IsSafetyRelevant(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        foreach (var pattern in _patterns)
        {
            if (pattern.EndsWith('*') ? key.StartsWith(pattern[..^1], StringComparison.Ordinal) : string.Equals(key, pattern, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
