using Cdax.Settings;

namespace Bazaar.Server.Gc;

/// <summary>The Gc module's contribution to the settings registry. The host composes it with the built-in keys.</summary>
public sealed class GcSettingContribution : ISettingContribution
{
    public IReadOnlyList<SettingDefinition> Settings => GcSettings.All;
}
