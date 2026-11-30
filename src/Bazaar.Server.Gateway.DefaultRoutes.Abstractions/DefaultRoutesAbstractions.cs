using Bazaar.Server.Gateway.Policy;

namespace Bazaar.Server.Gateway.DefaultRoutes;

/// <summary>
/// Registered by a provider module that can serve a delegated <c>custom/*</c> route, such as FreeLLMAPI (doc 05, "Delegated routes").
/// The default-route seeder writes nothing unless at least one is registered, which is how "when FreeLLMAPI is installed" is decided.
/// </summary>
public interface IDelegatedRouteProvider
{
    /// <summary>The gateway provider id whose models the delegated route may serve, for example <c>freellmapi</c>.</summary>
    string ProviderId { get; }
}

/// <summary>One shipped preset that routes through a delegated route (Charles and the juniors, doc 07 "Default roster").</summary>
/// <param name="PresetId">The preset id, for example <c>charles-boilerplate</c>.</param>
/// <param name="Route">The <c>custom/&lt;name&gt;</c> route the preset uses.</param>
/// <param name="Whitelist">The provider-qualified models the preset's policy lists.</param>
public sealed record DelegatedRoutePreset(string PresetId, string Route, IReadOnlyList<string> Whitelist);

/// <summary>The presets that use a delegated route.</summary>
public interface IDelegatedRoutePresetSource
{
    /// <summary>Every shipped preset whose route is a <c>custom/&lt;name&gt;</c> route.</summary>
    IReadOnlyList<DelegatedRoutePreset> GetDelegatedPresets();
}

/// <summary>The operator's whitelist override, the setting <c>gateway.delegated_route.default_whitelist</c>. Empty means none.</summary>
public interface IDelegatedWhitelistSource
{
    /// <summary>The provider-qualified models the operator allowed, or an empty list.</summary>
    Task<IReadOnlyList<string>> GetAsync(CancellationToken cancellationToken);
}

/// <summary>The seam to <c>gw_route</c>. The seeder only ever inserts a row that is not there.</summary>
public interface IDelegatedRouteStore
{
    /// <summary>True when a route row with this id exists, whoever wrote it.</summary>
    Task<bool> ExistsAsync(string routeId, CancellationToken cancellationToken);

    /// <summary>Writes a priority route with these members and this expected set.</summary>
    Task InsertAsync(string routeId, IReadOnlyList<ModelRef> members, IReadOnlyList<string> expectedSet, CancellationToken cancellationToken);
}
