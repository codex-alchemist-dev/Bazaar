using Cdax.Settings;

namespace Bazaar.Server.Company.Constitution.Gate;

/// <summary>The Constitution module's operator settings (docs/design/24, section 1, Acknowledgement gate; PROPOSED).</summary>
public static class ConstitutionSettings
{
    /// <summary>
    /// Whether the wake loop denies a wake to an agent whose Soul has not acknowledged the Constitution commit in force. Off by default
    /// until the Soul's own acknowledgement turn and the owner's acceptance path exist (coordinator decision, 2026-11-30): with it off
    /// the gate allows every wake and the module only records acknowledgements.
    /// </summary>
    public static readonly SettingKey<bool> ActivationGate = new(
        "constitution.activation_gate", false, SettingScope.Install, SettingRole.Operator,
        "Deny an agent's wake until its Soul has acknowledged the Constitution commit the owner accepted.");

    public static IReadOnlyList<SettingDefinition> All { get; } = [ActivationGate];
}

/// <summary>The Constitution module's contribution to the settings registry. The host composes it with the built-in keys.</summary>
public sealed class ConstitutionSettingContribution : ISettingContribution
{
    public IReadOnlyList<SettingDefinition> Settings => ConstitutionSettings.All;
}

/// <summary>
/// Reads the current <c>constitution.activation_gate</c> value. The settings store lives in Bazaar.Server, which this module does not
/// reference, so the host implements it over <c>ISettingStore</c> (the Interrupts precedent). With no reader registered the gate is off.
/// </summary>
public interface IConstitutionGateSettingReader
{
    /// <summary>True when the gate must deny wakes of agents that have not acknowledged.</summary>
    Task<bool> IsEnabledAsync(CancellationToken cancellationToken);
}
