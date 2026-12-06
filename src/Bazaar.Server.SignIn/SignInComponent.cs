using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.SignIn.Handoff;
using Bazaar.Server.WebAdmin;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SignIn;

/// <summary>
/// The interactive sign-in page and handoff-code store as a Bazaar Component (docs/design/32 sections 4 and 5). It registers the
/// refusing handoff store (the Postgres provider replaces it), the in-memory passkey challenge store, the adapter that lets the admin panel redeem codes, and a deny-all passkey verifier until an adapter replaces it.
/// </summary>
public sealed class SignInComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sign-in",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:sign-in"],
        SoftDependsOn: ["audit", "remote", "degradation"],
        Description: "Interactive sign-in page and one-time handoff code store, with a deny-all passkey verifier until an adapter replaces it.",
        Tags: ["auth", "identity"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(SignInOptions.Read(configuration));
        // No database, no handoff codes: the stand-in refuses to issue one and redeems nothing, so no credential is ever kept in process
        // memory, and health names the missing database until the Postgres provider replaces it (owner, 2026-12-06; doc 51 "Shared handoff store").
        services.TryAddSingleton<IHandoffCodeStore>(sp => new UnavailableHandoffCodeStore(
            DatabaseDegradation.Report(sp, ManifestDefinition.Id, "handoff-codes", "Sign-in Postgres")));
        services.TryAddSingleton<IPasskeyChallengeStore, InMemoryPasskeyChallengeStore>();
        services.TryAddSingleton<IPasskeyAssertionVerifier, DenyAllPasskeyVerifier>();
        services.TryAddSingleton<IAdminHandoffRedeemer, HandoffRedeemer>();
    }
}
