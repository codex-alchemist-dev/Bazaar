using System.Net;
using Bazaar.Conduit.Limits;
using Bazaar.Conduit.Settings;
using Bazaar.Conduit.Setup;
using Bazaar.Resilience;
using Bazaar.Server.Modules.Health;
using Cdax.Conduit;
using Cdax.Conduit.Security;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Conduit;

/// <summary>
/// Conduit (docs/design/39-conduit-remote-connectivity.md) as a Bazaar Component. It contributes the Conduit settings keys
/// (<see cref="ConduitSettingContribution"/>), so the setup plan, the wizard and the admin panel know them. Registrations only: no
/// I/O, and no module starts here. Every exposing module stays off until the owner approves it.
/// </summary>
public sealed class ConduitComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "conduit",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:conduit"],
        Description: "Remote connectivity for the server. Adds the Conduit settings keys; every exposing module stays off until the owner approves it.",
        Tags: ["infrastructure", "settings"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton<ISettingContribution, ConduitSettingContribution>();
        AddLimits(services);

        // The wizard's remote access check replaces the placeholder with the same id (doc 45 step 15b). It makes a real HTTPS request only
        // when the plan turns a named Cloudflare tunnel on.
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ISetupVerificationCheck>(sp => new RemoteReachabilityCheck(FetchStatusAsync, sp.GetRequiredService<TimeProvider>()));
    }

    /// <summary>
    /// Doc 49 section 5: the rate limiter and the sign-in lockout, bound from the <c>conduit.rate.*</c> and <c>conduit.lockout.*</c> keys. The
    /// host's <see cref="IConduitSettings"/> supplies the values (the shipped defaults when it registers none), a value past the floor is
    /// pulled back to it, and the ports (counter, audit, owner notice) are optional so the host can attach Kodo and the audit log.
    /// </summary>
    private static void AddLimits(IServiceCollection services)
    {
        services.TryAddSingleton<IConduitSettings, DefaultConduitSettings>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(sp => ConduitLimitBinder.Bind(sp.GetRequiredService<IConduitSettings>()));
        services.AddSingleton(sp => new ConduitRateLimiter(
            sp.GetRequiredService<ConduitBoundLimits>().Rate,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<IConduitLimitCounter>()));
        services.AddSingleton(sp => new ConduitAuthLockout(
            sp.GetRequiredService<ConduitBoundLimits>().Lockout,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<IConduitLockoutAudit>(),
            sp.GetService<IConduitOwnerNotifier>(),
            sp.GetService<IConduitLimitCounter>()));
    }

    private static readonly HttpClient _http = ResilientHttpClient.Create("conduit-status", HttpResilienceProfile.Probe());

    private static async Task<HttpStatusCode?> FetchStatusAsync(Uri uri, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            return response.StatusCode;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
