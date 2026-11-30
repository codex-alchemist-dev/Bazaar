using Bazaar.Server.Gateway.Policy;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Gateway.DefaultRoutes;

/// <summary>
/// Seeds the default delegated route of Charles and the juniors (doc 05, "Delegated routes (<c>custom/*</c>)"; CLAUDE.md, "Routing
/// defaults"): when a provider that can serve it is installed (FreeLLMAPI), each <c>custom/&lt;name&gt;</c> route that a shipped
/// preset uses gets a <c>gw_route</c> row whose expected set is the whitelist of cheaper code-capable models. Nothing is written when no
/// <see cref="IDelegatedRouteProvider"/> is registered. A route row that exists is never touched, so an operator's edit stays and a
/// second run changes nothing. No <c>auto</c> route or wildcard is ever written.
/// </summary>
/// <remarks>
/// The whitelist is the setting <c>gateway.delegated_route.default_whitelist</c> when the operator set it, otherwise the provider's
/// models in the presets' own whitelists (the default roster, doc 07). The expected set holds only models of an installed delegated
/// provider, because only those can be served by the upstream pick. Members are the same models, so each call names a listed model,
/// never <c>auto</c>. Which FreeLLMAPI profile model name a custom profile uses is not decided (doc 05b, open question 1).
/// </remarks>
public sealed partial class DefaultDelegatedRouteSeeder(
    IEnumerable<IDelegatedRouteProvider> providers,
    IDelegatedRoutePresetSource presets,
    IDelegatedWhitelistSource whitelist,
    IDelegatedRouteStore store,
    ILogger<DefaultDelegatedRouteSeeder> logger) : IHostedService
{
    /// <summary>Seeds every missing route once. Returns the ids of the routes this call wrote.</summary>
    public async Task<IReadOnlyList<string>> SeedAsync(CancellationToken cancellationToken = default)
    {
        var providerIds = providers.Select(p => p.ProviderId).ToHashSet(StringComparer.Ordinal);
        if (providerIds.Count == 0)
        {
            LogNoProvider(logger);
            return [];
        }

        var overrideEntries = await whitelist.GetAsync(cancellationToken).ConfigureAwait(false);
        var written = new List<string>();
        foreach (var group in presets.GetDelegatedPresets().Where(p => IsDelegatedRoute(p.Route)).GroupBy(p => p.Route, StringComparer.Ordinal))
        {
            var source = overrideEntries.Count > 0 ? overrideEntries : group.SelectMany(p => p.Whitelist).ToList();
            var members = Members(source, providerIds);
            if (members.Count == 0)
            {
                LogNoModels(logger, group.Key);
                continue;
            }

            if (await store.ExistsAsync(group.Key, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            await store.InsertAsync(group.Key, members, members.Select(m => m.ToString()).ToList(), cancellationToken).ConfigureAwait(false);
            LogSeeded(logger, group.Key, members.Count);
            written.Add(group.Key);
        }

        return written;
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken) =>
        _ = await SeedAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static bool IsDelegatedRoute(string route) =>
        RouteNames.IsDelegated(route) && route.Length > RouteNames.DelegatedPrefix.Length && RouteNames.IsValid(route);

    /// <summary>The distinct parseable models of an installed delegated provider. An <c>auto</c> model or wildcard never gets in.</summary>
    private static List<ModelRef> Members(IEnumerable<string> entries, HashSet<string> providerIds)
    {
        var members = new List<ModelRef>();
        foreach (var entry in entries)
        {
            if (ModelRef.TryParse(entry, out var model)
                && providerIds.Contains(model.ProviderId)
                && !model.ModelId.StartsWith("auto", StringComparison.OrdinalIgnoreCase)
                && !model.ModelId.Contains('*', StringComparison.Ordinal)
                && !members.Contains(model))
            {
                members.Add(model);
            }
        }

        return members;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Default delegated routes: no delegated-route provider is installed, so nothing is seeded.")]
    private static partial void LogNoProvider(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Default delegated routes: no allowed model of an installed provider for {Route}; the route is not seeded.")]
    private static partial void LogNoModels(ILogger logger, string route);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Default delegated routes: seeded {Route} over {Count} model(s).")]
    private static partial void LogSeeded(ILogger logger, string route, int count);
}
