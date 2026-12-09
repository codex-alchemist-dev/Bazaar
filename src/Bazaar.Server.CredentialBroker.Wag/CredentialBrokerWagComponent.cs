using Bazaar.Resilience;
using Bazaar.Server.CredentialBroker;
using Bazaar.Server.CredentialBroker.Grants;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Identity.Signing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CredentialBroker.Wag;

/// <summary>
/// The optional Workload Authorization Grant module (doc 97, PROPOSED). Off by default: with <c>Bazaar:Wag:Enabled</c> false it registers
/// the issuer, which refuses every call with <see cref="WagRefusal.Disabled"/>, creates no <c>wag</c> key and opens no endpoint. No other
/// project references it.
/// </summary>
public sealed class CredentialBrokerWagComponent : ICdaxModule
{
    /// <summary>The component id.</summary>
    public const string ModuleId = "credential-broker-wag";

    /// <summary>The named HTTP client of the token request, built by the resilience layer (a POST is never retried).</summary>
    public const string HttpClientName = "credential-broker-wag";

    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: ModuleId,
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["identity", "identity-signing", "audit", "credential-broker", "credential-broker-grants"],
        Provides: ["feature:credential-broker-wag"],
        EnabledByDefault: false,
        Description: "Optional Workload Authorization Grant issuer: signs a short ES256 JWT naming one agent through Identity's wag key, and does the RFC 7523 token request.",
        Tags: ["secrets", "security", "identity", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(WagConstants.ConfigurationSection);
        var options = WagOptions.FromValues(key => section[key]);
        services.TryAddSingleton(options);
        services.TryAddSingleton<IWagClaimSource, NoWagClaims>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IWagIssuer>(sp => new WagIssuer(
            sp.GetRequiredService<WagOptions>(),
            sp.GetService<ISigningKeyService>(),
            sp.GetService<IAuditLog>(),
            sp.GetRequiredService<IWagClaimSource>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddBazaarHttpClient(HttpClientName, HttpResilienceProfile.Api());
        services.TryAddSingleton<IWagTokenClient>(sp => new WagTokenClient(sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName), options.AllowLoopbackHttp));

        // The lease kind exists only when the module is switched on: with it off (or the module absent) the broker has no handler for
        // WagAccessToken and refuses the request Unavailable. The grant store defaults to one that fails closed; a database provider replaces it.
        if (options.Enabled)
        {
            services.TryAddSingleton<IWagGrantStore, UnavailableWagGrantStore>();
            services.AddSingleton<IBrokerLeaseKindHandler>(sp => new WagLeaseKindHandler(
                sp.GetRequiredService<IWagGrantStore>(),
                sp.GetRequiredService<IWagIssuer>(),
                sp.GetRequiredService<IWagTokenClient>(),
                sp.GetRequiredService<TimeProvider>()));

            // The grant route's detail seam: with the Grants module installed, an owner-approved grant may carry WAG detail. Without it nothing resolves this.
            services.AddSingleton<IGrantDetailWriter>(sp => new WagGrantDetailWriter(sp.GetRequiredService<IWagGrantStore>(), options.AllowLoopbackHttp));
        }

        services.AddModuleHealth(Manifest, ModuleProbe.Of(
            "wag-issuer-usable (needs Enabled, an https Issuer, the signing service and the audit log)",
            sp => !options.Enabled
                ? ProbeOutcome.Ok
                : options.Check() is null && sp.GetService<ISigningKeyService>() is not null && sp.GetService<IAuditLog>() is not null
                    ? ProbeOutcome.Ok
                    : ProbeOutcome.NotWired));
    }
}
