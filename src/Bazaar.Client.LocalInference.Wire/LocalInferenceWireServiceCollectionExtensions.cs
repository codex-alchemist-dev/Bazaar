using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.LocalInference.Escalation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Client.LocalInference.Wire;

/// <summary>Registers the wire binding for escalation (doc 31, Questions 7). The head supplies <see cref="IWireRequester"/>, and <see cref="IConnectivity"/> unless it is a <see cref="WireClient"/>.</summary>
public static class LocalInferenceWireServiceCollectionExtensions
{
    /// <summary>Adds the channel, the transport and the adapter. Settings come from <see cref="EscalationOptions"/>, which the head registers from <c>coworker.escalation.mode</c>.</summary>
    public static IServiceCollection AddBazaarLocalInferenceWire(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IEscalationChannel>(sp => new WireEscalationChannel(sp.GetRequiredService<IWireRequester>()));
        services.TryAddSingleton<IEscalationTransport>(sp => new WireEscalationTransport(sp.GetRequiredService<IEscalationChannel>()));
        services.TryAddSingleton<IConnectivity>(sp => new WireClientConnectivity(sp.GetRequiredService<WireClient>()));
        services.TryAddSingleton(sp => new EscalationAdapter(
            sp.GetRequiredService<IEscalationTransport>(),
            sp.GetService<EscalationOptions>() ?? new EscalationOptions(),
            sp.GetService<IConnectivity>()));
        return services;
    }
}
