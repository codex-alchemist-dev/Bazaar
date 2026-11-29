using Bazaar.Server.Gateway.Data;

namespace Bazaar.Server.Gateway.Policy;

/// <summary>Read side of the provider, model and route tables that the resolver needs.</summary>
public interface IGatewayDirectory
{
    ValueTask<GwProvider?> GetProviderAsync(string providerId, CancellationToken cancellationToken);

    ValueTask<GwModel?> GetModelAsync(ModelRef model, CancellationToken cancellationToken);

    ValueTask<GwRoute?> GetRouteAsync(string routeId, CancellationToken cancellationToken);
}
