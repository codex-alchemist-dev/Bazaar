using Bazaar.Server.Company.Constitution.Gate;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Host side of the Constitution wake gate (doc 24): the bridge from the settings store to the module, which cannot reference
/// Bazaar.Server. The module itself is <c>ConstitutionComponent</c>, listed in <see cref="HostComponents"/>.
/// </summary>
public static class ConstitutionHostComposition
{
    /// <summary>Registers the reader of <c>constitution.activation_gate</c>. Without it the gate stays off.</summary>
    public static IServiceCollection AddBazaarHostConstitution(this IServiceCollection services)
    {
        services.TryAddSingleton<IConstitutionGateSettingReader, SettingStoreConstitutionGateReader>();
        return services;
    }
}

/// <summary>Reads <c>constitution.activation_gate</c> from <see cref="ISettingStore"/>.</summary>
internal sealed class SettingStoreConstitutionGateReader(ISettingStore store) : IConstitutionGateSettingReader
{
    public Task<bool> IsEnabledAsync(CancellationToken cancellationToken) =>
        store.GetAsync(ConstitutionSettings.ActivationGate, cancellationToken: cancellationToken);
}
