using Bazaar.Roles.Abstractions;
using Bazaar.Server.Company;
using Bazaar.Server.Company.Postgres;
using Bazaar.Server.Gateway.Postgres;
using Bazaar.Server.Hosting;
using Bazaar.Server.InstanceIdentity;
using Bazaar.Server.InstanceIdentity.Postgres;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Modules.Postgres;
using Bazaar.Server.RateLimits;
using Bazaar.Server.Settings;
using Bazaar.Server.Setup.Constitution;
using Bazaar.Server.Setup.FirstRun;
using Bazaar.Server.Setup.FirstRun.Postgres;
using Bazaar.Server.Setup.Http;
using Bazaar.Server.Setup.IdentityKek;
using Bazaar.Server.Setup.Postgres;
using Bazaar.Server.Setup.Probes.Postgres;
using Bazaar.Server.Setup.Vault;
using Bazaar.Server.Vault.Index;
using Bazaar.Server.Vault.Postgres;
using Bazaar.Setup.Naming;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Cdax.Setup;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Setup.Host;

/// <summary>
/// Server setup as a Bazaar Component (docs/design/45-onboarding.md section 1.9, docs/design/40-core-feature-modules-audit.md). It
/// registers the apply engine, the provisioning API (its three routes are mapped by <see cref="SetupEndpointRouting.MapBazaarSetup"/> only when this
/// component is enabled), the durable Postgres stores, and the host adapters. It depends on <c>audit</c> (the audit log) and
/// <c>settings</c> (the registry and the settings audit sink). The component lives in this composition-root project because the
/// adapters bind <c>Bazaar.Server</c> types to the setup seams; the setup libraries themselves never reference the server.
/// </summary>
/// <remarks>
/// The component registers the real apply steps: <see cref="InstallSettingsStep"/> (the plan's install-scope settings), <see cref="CompanyProfileStep"/> (the company profile), <see cref="OwnerStep"/> (the owner) and
/// <see cref="ConstitutionSeedStep"/> (the default Constitution in the Vault) and <see cref="FirstRunSeedStep"/> (the first GC and default agent, over the Postgres stores in <c>Bazaar.Server.Setup.FirstRun.Postgres</c>). A host or test
/// can pass its own steps to the constructor instead, and those replace the defaults. A step whose backing store is not in the tree
/// is not registered (see doc 45 section 1.3 status rows). With no step registered, an apply of a plan that changes anything ends in
/// exit 3 with one audit row. The routes are gated: before an owner exists a call needs loopback and the one-time bootstrap code,
/// and afterwards the owner role.
/// </remarks>
public sealed class SetupComponent(IEnumerable<ISetupStep>? steps = null) : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "setup",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        // The bootstrap code and owner stores are the setup-postgres provider's, which this component registers and resolves.
        DependsOn: ["audit", "settings"],
        SoftDependsOn: ["setup-postgres", "setup-probes", "roles"],
        Provides: ["feature:setup"],
        Description: "Server setup wizard that applies first-run provisioning, exposes the setup API routes and keeps its state in Postgres.",
        Tags: ["setup", "platform"]);

    /// <summary>The apply steps passed to the constructor. Empty means the component registers its default steps.</summary>
    public IReadOnlyList<ISetupStep> Steps { get; } = [.. steps ?? []];

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest,
            ModuleProbe.Resolves<ISetupSettingCatalog>("setting-catalog"),
            ModuleProbe.Resolves<ISetupAccessGate>("access-gate"),
            ModuleProbe.Resolves<ISetupVerifier>("verifier"));
        // Presence of the marker is what MapBazaarSetup checks: no component, no routes (404).
        services.TryAddSingleton<SetupComponentMarker>();

        // Seams to the host. TryAdd, so a test or an operator's own implementation wins.
        services.TryAddSingleton<ISetupSettingCatalog>(sp => new RegistrySetupSettingCatalog(sp.GetRequiredService<SettingRegistry>()));
        services.TryAddSingleton<ISetupSettingAudit>(sp => new SettingAuditSinkSetupAudit(sp.GetRequiredService<ISettingAuditSink>()));
        services.TryAddSingleton<ISetupCallerAuthenticator, ConnectionSetupCallerAuthenticator>();
        services.TryAddSingleton<ISetupTransportPolicy, WireSetupTransportPolicy>();
        services.TryAddSingleton<ISetupProgressSource>(sp => new StepListProgressSource([.. sp.GetServices<ISetupStep>()]));

        // Durable owner and bootstrap-code stores on the one shared data source.
        services.TryAddSingleton<ISetupOwnerDirectory>(sp => new PostgresSetupOwnerDirectory(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton(sp => new PostgresBootstrapCodeStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IBootstrapCodeStore>(sp => new PostgresBootstrapCodeStoreAdapter(sp.GetRequiredService<PostgresBootstrapCodeStore>()));
        services.TryAddSingleton<ISetupAccessGate>(sp => new SetupAccessGate(
            sp.GetRequiredService<IBootstrapCodeStore>(), sp.GetRequiredService<ISetupOwnerDirectory>()));

        // The config-path door (doc 45 section 1.1): --setup-plan or BAZAAR_SETUP_PLAN applies a local plan file before serving. It starts
        // before the code issuer, so a plan that creates the owner retires the code and --setup-only never announces one.
        services.TryAddSingleton(SetupPlanStartOptions.FromConfiguration(configuration));
        services.TryAddSingleton<SetupPlanStartOutcome>();
        services.AddHostedService<SetupPlanOnStartService>();
        services.AddHostedService<SetupBootstrapCodeIssuer>();

        // The setup rate bucket needs a limiter; this registers the in-process one unless the host already has a limiter.
        services.AddBazaarRateLimits();

        // The verifier (doc 45 section 1.12). Probes answer infrastructure checks by id. Any ISetupVerificationCheck a module registers
        // replaces the placeholder with the same id, so a module owns its own check without Setup referencing it.
        services.TryAddSingleton<ISetupVerifier>(sp => new SetupVerifier(SetupVerificationChecks.Create(
            SetupVerificationProbeSet.Build(sp),
            replacements: sp.GetServices<ISetupVerificationCheck>())));

        services.AddBazaarSetupPostgres();
        services.AddBazaarModuleManagerPostgres();
        services.AddBazaarSetupProbesPostgres();
        RegisterSteps(services, configuration);
        services.AddSetupApply();
        services.AddSetupHttp();
    }

    private void RegisterSteps(IServiceCollection services, IConfiguration configuration)
    {
        if (Steps.Count > 0)
        {
            foreach (var step in Steps)
            {
                services.AddSingleton(step);
            }

            return;
        }

        services.AddSingleton<ISetupStep>(sp => new InstallSettingsStep(
            sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<ISetupSettingCatalog>(), BazaarSetupNaming.Options.MailBackends));
        services.AddSingleton<ISetupStep>(sp => new GatewaySourcesStep(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetService<IModelSourceCatalogue>() ?? BazaarSetupNaming.ModelSources));
        // The setup host composes the gateway feature, so it composes the gateway's Postgres stores too and never runs them in memory.
        services.AddBazaarGatewayPostgres();

        // Key custody (doc 45 step 5): the bootstrap key reference and the identity KEK provider are host configuration files under the
        // data root, which the host reads on its next start. Without a data root the steps fail with a message, never write elsewhere.
        services.AddBazaarSetupIdentityKek(_ => configuration[$"{BazaarHostOptions.SectionName}:DataRoot"] ?? string.Empty);

        // The company profile (install.identity) and the owner (owner, owner.recovery), applied before the seeds that need them: the
        // first-run seed finds the owner row this creates. The steps are in Bazaar.Server.Company, their Postgres stores and tables in Bazaar.Server.Company.Postgres.
        // The owner is the human holding the owner role; with the roles module present the owner step assigns it, without it the step skips that.
        services.TryAddSingleton<IOwnerRoleGrant>(sp =>
            sp.GetService<IRoleService>() is { } roles && sp.GetService<IRoleStore>() is { } store ? new RolesOwnerRoleGrant(roles, store) : NoOwnerRoleGrant.Instance);
        services.AddCompanySetup();
        services.AddCompanyPostgres();

        // The default Constitution in the Vault (doc 24), drafted just before the first-run seed so there is a commit to accept. The Vault
        // repository and writer identity come from the same Memory:Vault keys as the memory module. Unset, the step fails with a message.
        services.AddBazaarVaultPostgres();
        services.AddVaultIndexCatchUp();
        // The default Vault (doc 45 step 13a, PROPOSED) runs first and writes config/vault.json under the data root; the seed reads the keys when it
        // runs, from the host configuration and then from that file, so a fresh install seeds in one apply.
        var dataRoot = configuration[$"{BazaarHostOptions.SectionName}:DataRoot"] ?? string.Empty;
        services.AddBazaarSetupDefaultVault(_ => dataRoot, _ => key => configuration[key]);
        services.AddConstitutionSeed(() => ConstitutionVaultOptions.FromSettings(key => configuration[key] ?? DefaultVaultHostConfig.ReadValue(dataRoot, key)));

        // The first-run seed (doc 45 section 1.15) with its Postgres stores. It needs the owner step's row, so it runs after it.
        services.AddFirstRunPostgres();
        services.AddFirstRunSeed();

        // The instance id (doc 48 section 12): created once at setup, and again at startup for installs set up before this step existed.
        services.AddInstanceIdentityPostgres();
        services.AddInstanceIdentitySetup();
    }
}

/// <summary>Maps the provisioning routes for a host that ships <see cref="SetupComponent"/>.</summary>
public static class SetupEndpointRouting
{
    /// <summary>
    /// Maps the provisioning routes when the setup component is enabled in this host, and nothing otherwise, so a host without the
    /// component answers 404 on <c>/setup/*</c>. Call once from the composition root, after the services are built.
    /// </summary>
    public static IEndpointRouteBuilder MapBazaarSetup(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        if (routes.ServiceProvider.GetService<SetupComponentMarker>() is not null)
        {
            routes.MapSetupEndpoints();
        }

        return routes;
    }
}

/// <summary>Registered by <see cref="SetupComponent"/>; its presence in the container means the component is enabled.</summary>
internal sealed class SetupComponentMarker;
