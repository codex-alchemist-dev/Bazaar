using Microsoft.Extensions.Configuration;

namespace Bazaar.InstalledModules;

/// <summary>
/// Turns the owner's choices into <c>Cdax:Modules:&lt;id&gt;:Enabled</c> values, the one key the host already reads
/// (BAZAAR-COMPONENTS section 3). Add it before the environment sources so a deployment can still override a choice explicitly.
/// </summary>
public static class InstalledModulesConfiguration
{
    /// <summary>Adds the choices in <paramref name="store"/> as configuration. Read once, at configuration build time.</summary>
    public static IConfigurationBuilder AddInstalledModules(this IConfigurationBuilder builder, IInstalledModulesStore store)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(store);
        var values = store.Read().Choices.ToDictionary(
            kv => "Cdax:Modules:" + kv.Key + ":Enabled",
            kv => (string?)(kv.Value ? "true" : "false"),
            StringComparer.OrdinalIgnoreCase);
        return builder.AddInMemoryCollection(values);
    }
}
