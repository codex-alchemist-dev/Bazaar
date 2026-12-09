using Bazaar.Server.Gateway.Data;
using Bazaar.Server.Gateway.Policy;
using Bazaar.Server.Gateway.Postgres;
using Bazaar.Server.Souls.Presets;
using Cdax.Settings;

namespace Bazaar.Server.Gateway.DefaultRoutes;

/// <summary>The presets of the shipped roster (doc 07, "Default roster") whose model policy routes through a <c>custom/*</c> route.</summary>
public sealed class RosterDelegatedRoutePresetSource : IDelegatedRoutePresetSource
{
    private readonly Lazy<List<DelegatedRoutePreset>> _presets = new(Load);

    /// <inheritdoc />
    public IReadOnlyList<DelegatedRoutePreset> GetDelegatedPresets() => _presets.Value;

    private static List<DelegatedRoutePreset> Load() =>
        DefaultPresetRoster.Load()
            .Where(p => RouteNames.IsDelegated(p.ModelPolicy.Route))
            .Select(p => new DelegatedRoutePreset(p.Id, p.ModelPolicy.Route, p.ModelPolicy.Whitelist))
            .ToList();
}

/// <summary>Reads <c>gateway.delegated_route.default_whitelist</c> from the settings store.</summary>
public sealed class SettingsDelegatedWhitelistSource(ISettingStore settings) : IDelegatedWhitelistSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetAsync(CancellationToken cancellationToken) =>
        await settings.GetAsync(GatewaySettings.DelegatedRouteDefaultWhitelist, cancellationToken: cancellationToken).ConfigureAwait(false);
}

/// <summary>Adapts <see cref="GatewayDirectoryRepository"/>: a read to see whether the route exists, then an insert of the new row.</summary>
public sealed class RepositoryDelegatedRouteStore(GatewayDirectoryRepository directory) : IDelegatedRouteStore
{
    /// <inheritdoc />
    public async Task<bool> ExistsAsync(string routeId, CancellationToken cancellationToken) =>
        await directory.GetRouteAsync(routeId, cancellationToken).ConfigureAwait(false) is not null;

    /// <inheritdoc />
    public Task InsertAsync(string routeId, IReadOnlyList<ModelRef> members, IReadOnlyList<string> expectedSet, CancellationToken cancellationToken) =>
        directory.UpsertRouteAsync(new GwRoute(routeId, RouteStrategy.Priority, members, expectedSet), cancellationToken);
}
