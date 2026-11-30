using Bazaar.Components.ManagedPostgres;
using Bazaar.Components.ManagedPostgres.Secrets;
using Bazaar.Search;
using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Components.Backup;
using Bazaar.Server.Components.Backup.Offsite;
using Bazaar.Server.Gateway.Usage;
using Bazaar.Server.Host.Recovery;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Host.Status;
using Bazaar.Server.Hosting;
using Bazaar.Server.LoopGuard;
using Bazaar.Server.LoopGuard.Postgres;
using Bazaar.Server.OutcomeLedger;
using Bazaar.Server.OutcomeLedger.Postgres;
using Bazaar.Server.Portability.Sandbox;
using Bazaar.Server.Providers;
using Bazaar.Server.Providers.Linux;
using Bazaar.Server.Providers.Windows;
using Bazaar.Server.Providers.Windows.Postgres;
using Bazaar.Server.PsychWard;
using Bazaar.Server.PsychWard.Postgres;
using Bazaar.Server.Reputation.Postgres;
using Bazaar.Server.Secrets;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Settings;
using Bazaar.Server.Souls.Postgres;
using Bazaar.Server.Souls.Postgres.Retirement;
using Bazaar.Server.WebAdmin;
using Bazaar.Server.Remote.Wire;
using Bazaar.Server.Wire.Connection;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Host.Composition;

/// <summary>One <c>AddXxx</c> per module. <c>Program.cs</c> only calls these; HOST1 is the only place modules are wired.</summary>
public static class HostCompositionExtensions
{
    /// <summary>Startup sequence, instance lock, readiness checks and the status listener options (doc 03 steps 3 to 7, WP7).</summary>
    public static IServiceCollection AddBazaarHostRuntime(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<BazaarStatusOptions>().Bind(configuration.GetSection(BazaarStatusOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<BazaarStatusOptions>, BazaarStatusOptionsValidator>();
        services.AddOptions<BazaarReadinessOptions>().Bind(configuration.GetSection(BazaarReadinessOptions.SectionName));
        services.TryAddSingleton<HostState>();
        services.TryAddSingleton<IAdminStatusSource, HostAdminStatusSource>();
        services.TryAddSingleton<HostExitCode>();
        // Managed PostgreSQL (packaging.md P5). External mode is the default and leaves the configured secret reference in charge.
        // Windows keeps the managed superuser password under DPAPI. The component's file store refuses to run there.
        if (OperatingSystem.IsWindows())
        {
            var passwordPath = (configuration.GetSection(ManagedPostgresOptions.SectionName).Get<ManagedPostgresOptions>() ?? new ManagedPostgresOptions())
                .ResolvedPasswordStorePath;
            services.TryAddSingleton<IManagedPasswordStore>(new DpapiManagedPasswordStore(passwordPath));
            services.TryAddSingleton<IDataDirectoryAccessRestrictor>(new WindowsDataDirectoryAccessRestrictor());
        }

        services.AddBazaarManagedPostgres(configuration);
        services.TryAddSingleton<DatabaseConnection>();
        // Module repositories take the shared data source; resolving it blocks once on the bootstrap secret read.
        services.TryAddSingleton(sp => sp.GetRequiredService<DatabaseConnection>().GetAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult());
        services.TryAddSingleton<IInstanceLock, PostgresInstanceLock>();
        services.TryAddSingleton<ISchemaGate, MigrationSchemaGate>();
        services.AddSetupVerificationSeams();
        services.AddSingleton<IReadinessCheck, DatabaseReadinessCheck>();
        services.AddSingleton<IReadinessCheck, InstanceLockReadinessCheck>();
        services.AddSingleton<IReadinessCheck, ProviderReadinessCheck>();
        services.AddHostedService<StartupSequence>();

        // The doc 51 status port, and its file for the resident TUI (doc 58). An explicitly empty Bazaar:Ops:StatusFile turns the file off.
        services.TryAddSingleton<IAdminStatusSource, HostAdminStatusSource>();
        var statusFile = configuration["Bazaar:Ops:StatusFile"];
        if (statusFile is not { Length: 0 })
        {
            var statusPath = AdminStatusFile.ResolvePath(statusFile, configuration["Bazaar:Ops:DataDirectory"]);
            services.AddHostedService(sp => new AdminStatusFileService(
                sp.GetRequiredService<IAdminStatusSource>(), statusPath, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<AdminStatusFileService>>()));
        }

        return services;
    }

    /// <summary>
    /// Doc 03 WP5: startup lease recovery sweep (step 6) and shutdown checkpoint. Call after <see cref="AddBazaarHostRuntime"/> so the hosted
    /// service starts after <c>StartupSequence</c>. TODO(component): move into the component model once PR #125 merges.
    /// </summary>
    public static IServiceCollection AddBazaarRecoveryHook(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<RecoveryHookOptions>().Bind(configuration.GetSection(RecoveryHookOptions.SectionName));
        services.TryAddSingleton<ILeaseRecoveryRunner, LeaseRecoveryRunner>();
        services.TryAddSingleton<RecoveryHookState>();
        services.AddSingleton<IReadinessCheck, RecoverySweepReadinessCheck>();
        services.AddHostedService<RecoveryHostedService>();
        return services;
    }

    /// <summary>
    /// Bootstrap secret references for hosts and subcommands that build a service collection outside the component pass: the
    /// secrets component plus the platform providers, which each register their own OS resolver behind their platform guard.
    /// The running host gets the same registrations from <c>HostComponents</c>.
    /// </summary>
    public static IServiceCollection AddBazaarSecrets(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var configuration = new ConfigurationBuilder().Build();
        new SecretsComponent().AddServices(services, configuration);
        new ProvidersWindowsComponent().AddServices(services, configuration);
        new ProvidersLinuxComponent().AddServices(services, configuration);
        return services;
    }

    /// <summary>
    /// Registers the OS service host providers and the capability report (doc 03, "Provider modules"). Providers are plain modules: nothing
    /// here chooses among them, and every provider registered in DI, from this method or from a module, is listed in the report with its own
    /// status. A consuming module decides what to do with several.
    /// </summary>
    public static IServiceCollection AddBazaarProviders(this IServiceCollection services)
    {
        foreach (var serviceHost in WindowsProviders.ServiceHostCandidates().Concat(LinuxProviders.ServiceHostCandidates()))
        {
            services.AddSingleton<IServiceHostProvider>(serviceHost);
        }

        // Sealed bootstrap file identity (doc 61): the OS provider reads file identity for imports, chosen here by OS.
        if (OperatingSystem.IsWindows())
        {
            Bazaar.Server.SealedBootstrap.WindowsSealedBootstrapServices.AddWindowsSealedBootstrapProviders(services);
        }
        else if (OperatingSystem.IsLinux())
        {
            Bazaar.Server.SealedBootstrap.LinuxSealedBootstrapServices.AddLinuxSealedBootstrapProviders(services);
        }

        // Sealed passport folder access (doc 61): owner-only folders and the root check, chosen here by OS.
        if (OperatingSystem.IsWindows())
        {
            Bazaar.Server.SealedPassport.Windows.SealedPassportWindowsServiceCollectionExtensions.AddSealedPassportWindows(services);
        }
        else if (OperatingSystem.IsLinux())
        {
            Bazaar.Server.SealedPassport.Linux.SealedPassportLinuxServiceCollectionExtensions.AddSealedPassportLinux(services);
        }

        // Sealed storage zeroer (doc 61): the OS provider registers itself with the static wipe helpers, so it is chosen here by OS.
        if (OperatingSystem.IsWindows())
        {
            Bazaar.Server.SealedStorage.Windows.WindowsSealedStorageExtensions.AddSecureFileZeroer(services);
        }
        else if (OperatingSystem.IsLinux())
        {
            Bazaar.Server.SealedStorage.Linux.LinuxSealedStorageExtensions.AddSecureFileZeroer(services);
        }

        if (OperatingSystem.IsWindows())
        {
            // Built when first resolved, so a host with no data root configured fails only when something asks for the VM provider.
            services.AddSingleton<IVmProvider>(sp =>
                WindowsProviders.VmCandidates(sp.GetRequiredService<IOptions<BazaarHostOptions>>().Value.DataRoot).Single());
        }

        services.TryAddSingleton(sp => new ProviderCapabilityReport(
            sp.GetServices<IProvider>()
                .Concat(sp.GetServices<IServiceHostProvider>())
                .Concat(sp.GetServices<IVmProvider>())
                .Concat(sp.GetServices<ICacheProvider>())
                .Concat(sp.GetServices<ISearchProvider>())
                .Distinct()));
        return services;
    }

    /// <summary>
    /// Wire connection manager and codec, and the connection authenticator (doc 02, doc 32 section 5). The socket route is mapped by the wire
    /// module's own <c>UseBazaarWire</c>. Which authenticator answers is an explicit choice, in this order: the development authenticator
    /// only when <c>Bazaar:DevAuth:Enabled</c> registered it (<c>AddBazaarDevAuth</c> runs first); otherwise the access-token authenticator
    /// when the remote wire part is composed (<c>AddBazaarRemoteWire</c>, from <c>AddBazaarRemoteAuth</c>); otherwise one that refuses every
    /// credential, so nothing unauthenticated is ever accepted.
    /// </summary>
    public static IServiceCollection AddBazaarHostWire(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddBazaarWire(configuration);
        services.TryAddSingleton<IConnectionAuthenticator>(sp =>
            sp.GetService<AccessTokenConnectionAuthenticator>() is { } production ? production : new DenyAllAuthenticator());
        return services;
    }

    /// <summary>Taint policy, loop guard and usage accounting. In-memory stores stand in until the database repositories (GW3, GW8) are wired.</summary>
    public static IServiceCollection AddBazaarAgentSafety(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(TaintPolicy.Default);
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<LoopGuardOptions>()
            .BindConfiguration(LoopGuardOptions.SectionName)
            .Validate(options =>
            {
                try
                {
                    options.Validate();
                    return true;
                }
                catch (ArgumentException)
                {
                    return false;
                }
            }, "Loop guard limits are invalid.");
        services.TryAddSingleton<ILoopGuard>(sp => new LoopGuardFacade(
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IOptions<LoopGuardOptions>>().Value));
        services.TryAddSingleton<IUsageStore, InMemoryUsageStore>();
        services.TryAddSingleton<UsageRecorder>();
        services.AddBazaarSoulBindingsPostgres();
        services.AddBazaarSoulVersioningPostgres();
        services.AddBazaarRetirementLedgerPostgres();
        services.AddBazaarPsychWard();
        services.AddBazaarPsychWardPostgres();
        services.AddReputationPostgres();
        services.AddBazaarOutcomeLedger();
        services.AddOutcomeLedgerPostgres();
        services.AddBazaarLoopGuardPostgres();
        services.AddBazaarLoopTripHandling();
        return services;
    }

    /// <summary>
    /// Feeds the backup component's offsite policy from the settings store and its credentials reference from the secret
    /// resolver (doc 33, "Offsite composition [PROPOSED]"). Replaces the component's fail-closed defaults. Run after the components.
    /// </summary>
    public static IServiceCollection AddBazaarBackupOffsite(this IServiceCollection services)
    {
        // The offsite keys live in the backup module, so the settings registry learns them through a contribution (doc 33).
        services.AddSingleton<ISettingContribution, BackupSettingContribution>();
        services.Replace(ServiceDescriptor.Singleton<IBackupOffsiteOptions, SettingsBackupOffsiteOptions>());
        services.Replace(ServiceDescriptor.Singleton<IOffsiteCredentialSource, ResolverOffsiteCredentialSource>());
        return services;
    }
}

/// <summary>The backup module's contribution to the settings registry, so the store knows the offsite keys.</summary>
internal sealed class BackupSettingContribution : ISettingContribution
{
    public IReadOnlyList<SettingDefinition> Settings => BackupSettings.All;
}

/// <summary>Reads the offsite policy from the settings store on every call, so a changed setting applies to the next upload.</summary>
internal sealed class SettingsBackupOffsiteOptions(ISettingStore settings) : IBackupOffsiteOptions
{
    // The shipped key object from the registry, so the store's registry check (same instance) accepts it.
    private static readonly SettingKey<bool> _includeCookieProfiles =
        (SettingKey<bool>)SecuritySettings.All.Single(d => d.Name == "security.backup.include_cookie_profiles");

    public async Task<BackupOffsiteSettings> GetAsync(CancellationToken ct) => new(
        await settings.GetAsync(BackupSettings.OffsiteTarget, cancellationToken: ct).ConfigureAwait(false),
        await settings.GetAsync(BackupSettings.OffsiteResticPath, cancellationToken: ct).ConfigureAwait(false),
        await settings.GetAsync(BackupSettings.OffsiteRepository, cancellationToken: ct).ConfigureAwait(false),
        await settings.GetAsync(BackupSettings.OffsiteCredentialsRef, cancellationToken: ct).ConfigureAwait(false),
        await settings.GetAsync(_includeCookieProfiles, cancellationToken: ct).ConfigureAwait(false),
        await settings.GetAsync(BackupSettings.OffsiteDirectory, cancellationToken: ct).ConfigureAwait(false));
}

/// <summary>
/// Resolves the offsite credentials reference through <see cref="ISecretResolver"/> (bootstrap families only for now; the
/// <c>secret://bazaar/</c> store scheme has no resolver yet, so such a reference fails the upload closed, doc 14).
/// </summary>
internal sealed class ResolverOffsiteCredentialSource(ISecretResolver resolver) : IOffsiteCredentialSource
{
    public async Task<string> ReadAsync(string reference, CancellationToken ct) =>
        await resolver.ResolveAsync(reference, ct).ConfigureAwait(false);
}
