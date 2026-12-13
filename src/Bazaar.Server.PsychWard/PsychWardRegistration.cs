using Bazaar.LoopGuard.Abstractions;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.PsychWard.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.PsychWard;

/// <summary>Composition of the Psych Ward module.</summary>
public static class PsychWardRegistration
{
    /// <summary>
    /// Registers the ward, vents and the loop-guard hand-off. Call before the loop-guard module's registration so this
    /// <see cref="IPsychWardGate"/> wins over its no-op default. Settings default to doc 26's shipped values; the host may
    /// register its own <see cref="PsychWardSettings"/> first. The host must register an <c>ITextSanitizer</c>. Stores are
    /// in-memory here; call <c>AddBazaarPsychWardPostgres</c> (module <c>Bazaar.Server.PsychWard.Postgres</c>) to replace them with
    /// the Postgres stores (migrations in <c>Sql/components/psych_ward</c>).
    /// Ward and vent GC entries are written when the host registers an <c>IGcProvisioner</c>, an <c>IGcLogWriter</c> and and an
    /// <c>IWardPrincipalDirectory</c> (or an <c>IWardOwnerSource</c> with a database, which builds one); otherwise the journal writes nothing.
    /// </summary>
    public static IServiceCollection AddBazaarPsychWard(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(new PsychWardSettings());
        services.TryAddSingleton<IWardStayStore, UnavailableWardStayStore>();
        services.TryAddSingleton<IVentStore, UnavailableVentStore>();
        services.TryAddSingleton<IWardOwnerSource, NoWardOwnerSource>();
        services.TryAddSingleton<IWardPrincipalDirectory, NoWardPrincipalDirectory>();
        services.TryAddSingleton<IWardJournal>(sp =>
            sp.GetService<IGcProvisioner>() is { } provisioner
            && sp.GetService<IGcLogWriter>() is { } writer
            && sp.GetRequiredService<IWardPrincipalDirectory>() is { } directory and not NoWardPrincipalDirectory
                ? new GcWardJournal(provisioner, writer, directory)
                : new UnavailableWardJournal(sp.GetService<ILoggerFactory>()?.CreateLogger("Bazaar.Server.PsychWard.Journal")));
        services.TryAddSingleton<IPsychWardService, PsychWardService>();
        services.TryAddSingleton<IVentService, VentService>();
        // The permission gate (CodingPermissions) picks this up when it is built; pushes, merges and public posts by a warded agent are refused.
        services.TryAddSingleton<Bazaar.Server.CodingPermissions.IAgentClassRestriction>(sp => new WardClassRestriction(
            sp.GetRequiredService<IPsychWardService>(),
            sp.GetRequiredService<IWardStayStore>(),
            sp.GetRequiredService<IWardJournal>(),
            sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IWardTriggerIntake, WardTriggerIntake>();
        // Replace, not TryAdd: the loop-guard module registers an unavailable gate by TryAdd, and this one must win whichever component runs first.
        services.Replace(ServiceDescriptor.Singleton<IPsychWardGate, PsychWardGate>());
        return services;
    }
}
