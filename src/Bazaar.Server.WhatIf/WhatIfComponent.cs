using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.WhatIf;

/// <summary>
/// The What If Engine (docs/design/26-fun-systems.md section 3) as a Bazaar Component. Its SQL is the <c>what_if</c> migration
/// namespace, embedded in the <c>Bazaar.Server.WhatIf.Postgres</c> project (<c>Sql/components/what_if</c>) and read by the host's component migration source.
/// </summary>
/// <remarks>
/// The sandbox runner and its VM host, push gate and quota have no production binding yet. Each one fails closed at resolve time with a
/// <see cref="PartUnavailableException"/> that names the port, so no run can start until a host binds real ports. The fork source and report
/// sink are bound by <c>Bazaar.Server.WhatIf.Host</c>. Test projects bind deterministic fakes themselves.
/// </remarks>
public sealed class WhatIfComponent : ICdaxModule
{
    /// <summary>Configuration key for <c>what_if.reputation_weight</c>.</summary>
    public const string ReputationWeightConfigKey = "WhatIf:ReputationWeight";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "what-if",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["degradation"],
        Provides: ["feature:what-if"],
        Description: "What If Engine that runs hypothetical company scenarios; its SQL is embedded here.",
        Tags: ["company", "data"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarWhatIf(configuration);
    }
}

public static class WhatIfRegistration
{
    /// <summary>
    /// Registers settings (validated, default 0; an invalid value degrades to 0 and is reported), the engine, and a fail-closed default for every port that has no production binding.
    /// <c>WhatIfPostgresComponent</c> replaces the run store; <see cref="WhatIfVmRunnerRegistration.AddBazaarWhatIfVmRunner"/> replaces the runner.
    /// </summary>
    public static IServiceCollection AddBazaarWhatIf(this IServiceCollection services, IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        // A bad weight must not stop the host: fall back to the safe default 0 (reputation ignored, doc 26 rule 2) and report a degraded part.
        var configured = configuration?[WhatIfComponent.ReputationWeightConfigKey];
        services.AddDegradationNeed("what-if", "settings");
        services.TryAddSingleton(sp =>
        {
            if (string.IsNullOrWhiteSpace(configured))
                return new WhatIfSettings(0);
            if (decimal.TryParse(configured, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var weight)
                && weight is >= 0m and <= 1m)
                return new WhatIfSettings(weight);
            sp.GetService<IDegradedParts>()?.Report("what-if", "settings", [$"{WhatIfSettings.ReputationWeightKey} (invalid value, using 0)"]);
            return new WhatIfSettings(0);
        });
        services.TryAddSingleton<IWhatIfRunStore>(_ => throw Unbound(nameof(IWhatIfRunStore)));
        services.TryAddSingleton<ISandboxRunner>(_ => throw Unbound(nameof(ISandboxRunner)));
        services.TryAddSingleton<ISandboxVmHost>(_ => throw Unbound(nameof(ISandboxVmHost)));
        services.TryAddSingleton<ISandboxPushGate>(_ => throw Unbound(nameof(ISandboxPushGate)));
        services.TryAddSingleton<ISandboxQuota>(_ => throw Unbound(nameof(ISandboxQuota)));
        services.TryAddSingleton<IWhatIfForkSource>(_ => throw Unbound(nameof(IWhatIfForkSource)));
        services.TryAddSingleton<IWhatIfReportSink>(_ => throw Unbound(nameof(IWhatIfReportSink)));
        services.TryAddSingleton(sp => new WhatIfEngine(
            sp.GetRequiredService<ISandboxRunner>(),
            sp.GetRequiredService<IWhatIfRunStore>(),
            sp.GetRequiredService<IWhatIfForkSource>(),
            sp.GetRequiredService<IWhatIfReportSink>(),
            sp.GetRequiredService<WhatIfSettings>(),
            sp.GetService<TimeProvider>()));
        return services;
    }

    private static PartUnavailableException Unbound(string port) => new(new DegradedPart("what-if", port, [port]));
}
