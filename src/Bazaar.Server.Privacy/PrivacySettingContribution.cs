using Cdax.Settings;

namespace Bazaar.Server.Privacy;

/// <summary>The privacy module's contribution to the settings registry (doc 03).</summary>
public sealed class PrivacySettingContribution : ISettingContribution
{
    public IReadOnlyList<SettingDefinition> Settings => PrivacySettings.All;
}
