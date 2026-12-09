using Bazaar.Resilience;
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
        SoftDependsOn: ["identity", "identity-signing", "audit", "credential-broker"],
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
        services.TryAddSingleton<IWagTokenClient>(sp => new WagTokenClient(sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName)));
        services.AddModuleHealth(Manifest, ModuleProbe.Of(
            "wag-issuer-usable (needs Enabled, an https Issuer, the signing service and the audit log)",
            sp => !options.Enabled
                ? ProbeOutcome.Ok
                : options.Check() is null && sp.GetService<ISigningKeyService>() is not null && sp.GetService<IAuditLog>() is not null
                    ? ProbeOutcome.Ok
                    : ProbeOutcome.NotWired));
    }
}
