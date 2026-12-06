using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Backup.RestoreVerification;

/// <summary>
/// Restore verification and drill planning inputs (doc 76 section 10, doc 33) as their own module beside the backup component, which it does
/// not change. Settings section <c>Bazaar:Backup:RestoreVerification</c> (<c>SamplePercent</c>, <c>Concurrency</c>, <c>RtoTargetHours</c>,
/// <c>StalePercent</c>, <c>SafetyFactor</c>); an unset or invalid value keeps the documented default, and a lower bound is never loosened.
/// The object store and the reference source have no production binding here: until a host module binds them every run fails closed
/// (a report that is not clean), it never reports an unread source as clean.
/// </summary>
public sealed class RestoreVerificationComponent : ICdaxModule
{
    /// <summary>The manifest. Optional and off by default; <c>backup</c> and <c>kodo</c> are soft because the module only reads through ports.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "backup-restore-verification",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["audit"],
        Provides: ["backup-verification:restore"],
        SoftDependsOn: ["backup", "kodo", "archive-sync"],
        EnabledByDefault: false,
        Description: "Restore verification report (objects, then database, then verify), sampled integrity checks and restore-drill planner inputs.",
        Tags: ["backup", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Of("verifier-self-test", _ => RestoreVerificationSelfTest.Passes() ? ProbeOutcome.Ok : ProbeOutcome.Broken),
            ModuleProbe.Resolves<IRestoredObjectStore>(),
            ModuleProbe.Resolves<IRestoredReferenceSource>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(_ => Options(configuration.GetSection("Bazaar:Backup:RestoreVerification")));
        services.TryAddSingleton<IRestoredObjectStore>(_ => throw Unbound(nameof(IRestoredObjectStore)));
        services.TryAddSingleton<IRestoredReferenceSource>(_ => throw Unbound(nameof(IRestoredReferenceSource)));
        services.TryAddSingleton(sp => new RestoreVerifier(
            sp.GetRequiredService<IRestoredObjectStore>(), sp.GetRequiredService<IRestoredReferenceSource>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(sp => new IntegritySampler(sp.GetRequiredService<IRestoredObjectStore>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<RestoreVerificationService>(sp => new RestoreVerificationService(
            sp.GetRequiredService<RestoreVerifier>(),
            sp.GetRequiredService<IntegritySampler>(),
            sp.GetRequiredService<Bazaar.Server.Security.Audit.IAuditLog>(),
            sp.GetRequiredService<RestoreVerificationOptions>(),
            sp.GetRequiredService<TimeProvider>()));
    }

    /// <summary>Reads the options from <paramref name="section"/>; a missing, malformed or out-of-range value keeps its default.</summary>
    public static RestoreVerificationOptions Options(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        var d = RestoreVerificationOptions.Default;
        var rtoHours = Number(section["RtoTargetHours"], d.Planner.RtoTarget.TotalHours, 0.01, 24 * 365);
        return new RestoreVerificationOptions(
            (int)Number(section["SamplePercent"], d.SamplePercent, 0, 100),
            (int)Number(section["Concurrency"], d.Concurrency, 1, 256),
            new DrillPlannerOptions(
                TimeSpan.FromHours(rtoHours),
                (int)Number(section["StalePercent"], d.Planner.StalePercent, 1, 1000),
                Number(section["SafetyFactor"], d.Planner.SafetyFactor, 1, 100)));
    }

    private static double Number(string? text, double fallback, double min, double max) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)
        && double.IsFinite(value) && value >= min && value <= max
            ? value
            : fallback;

    private static InvalidOperationException Unbound(string port) => new(
        $"Restore verification port {port} has no production binding yet (docs/design/76-reimport-and-export-framework.md section 10). " +
        "Bind it to the restored object store and database before running a verification.");
}

/// <summary>The module's built-in fixture (doc 76 section 5.7 pattern): the verifier must tell every kind of finding apart and respect the order.</summary>
internal static class RestoreVerificationSelfTest
{
    /// <summary>True when the pure rules hold: the order check and the clean flag.</summary>
    public static bool Passes()
    {
        RestoreStep[] good = [RestoreStep.Objects, RestoreStep.Database, RestoreStep.Verify];
        RestoreStep[] reversed = [RestoreStep.Database, RestoreStep.Objects, RestoreStep.Verify];
        var clean = new RestoreVerificationReport(good, [], [], [], [], 1, 1, DateTimeOffset.UnixEpoch);
        var dirty = clean with { UnreferencedObjects = ["x"] };
        return RestoreOrder.Violation(good) is null
            && RestoreOrder.Violation(reversed) is not null
            && RestoreOrder.Violation([RestoreStep.Verify]) is not null
            && clean.Clean
            && !dirty.Clean;
    }
}
