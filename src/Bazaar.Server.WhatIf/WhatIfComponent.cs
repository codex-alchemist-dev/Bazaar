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
/// The sandbox runner and its VM host, push gate and quota, the fork source (Time Machine) and the report sink have no production
/// binding yet. Each one fails closed at resolve time with an <see cref="InvalidOperationException"/> that names the port, so the
/// engine cannot be built, and no run can start, until a host binds real ports. Test projects bind deterministic fakes themselves.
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
    /// Registers settings (validated, default 0), the engine, and a fail-closed default for every port that has no production binding.
    /// <c>WhatIfPostgresComponent</c> replaces the run store; <see cref="WhatIfVmRunnerRegistration.AddBazaarWhatIfVmRunner"/> replaces the runner.
    /// </summary>
    public static IServiceCollection AddBazaarWhatIf(this IServiceCollection services, IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var weight = 0m;
        if (configuration?[WhatIfComponent.ReputationWeightConfigKey] is { Length: > 0 } text)
        {
            if (!decimal.TryParse(text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out weight))
                throw new FormatException($"{WhatIfSettings.ReputationWeightKey} is not a decimal number.");
        }

        services.TryAddSingleton(new WhatIfSettings(weight));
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

    private static InvalidOperationException Unbound(string port) => new(
        $"What If port {port} has no production binding yet (docs/design/26-fun-systems.md section 3; docs/FEATURES.md). " +
        "The What If Engine cannot run until the host binds it.");
}
