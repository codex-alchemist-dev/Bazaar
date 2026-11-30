using Cdax.Settings;

namespace Bazaar.Server.Presence;

/// <summary>
/// The <c>presence.*</c> keys that docs/design/09 ("Settings") assigns to the work-life simulation's presence input. Both are
/// registered with the settings registry, so the operator sees them and every change is audited.
/// </summary>
public static class PresenceSettings
{
    // Bazaar registers the agent level in BazaarSettingScopes; scope equality is by name.
    private static readonly SettingScope _agentScope = SettingScope.Parse("agent");

    /// <summary>The base label for an on-shift agent that is idle, waiting or drafting. The projector adds the <c>idle</c> overlay.</summary>
    public static readonly SettingKey<string> IdleLabel = new(
        "presence.idle_label", "working", _agentScope, SettingRole.Owner,
        "The presence label for an on-shift agent that is idle, waiting or drafting. The default is working, with an idle overlay.",
        validate: label => string.IsNullOrWhiteSpace(label) ? "must not be empty" : null);

    /// <summary>What other agents see when an agent is out because of a provider spend cap. The owner always sees the true reason.</summary>
    public static readonly SettingKey<string> SpendCapLabelForAgents = new(
        "presence.spend_cap_label_for_agents", "on vacation", SettingScope.Install, SettingRole.Operator,
        "What other agents see when an agent is out because of a provider spend cap. The owner always sees the true reason and reset time.",
        validate: label => string.IsNullOrWhiteSpace(label) ? "must not be empty" : null);

    /// <summary>Every <c>presence.*</c> key.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [IdleLabel, SpendCapLabelForAgents];
}

/// <summary>The presence module's contribution to the settings registry. The host composes it with the built-in keys.</summary>
public sealed class PresenceSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => PresenceSettings.All;
}
