using Bazaar.Server.Modules.Health;
using Bazaar.Server.Playtest.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Playtest;

/// <summary>
/// Playtest Mode Tier A (docs/design/26-fun-systems.md section 7) as a Bazaar Component. Its SQL is the <c>playtest</c> migration
/// namespace, embedded in <c>Bazaar.Server.Playtest.Postgres</c>. The headless host, project hasher and note writer have no production
/// binding yet (the real VM runner and reader session are separate work packages), so they fail closed at resolve time, as does the
/// run store until <c>PlaytestPostgresComponent</c> binds it.
/// </summary>
public sealed class PlaytestComponent : ICdaxModule
{
    /// <summary>Migration namespace and history key for this component's SQL. Equals <see cref="ComponentManifest.MigrationNamespace"/>.</summary>
    public const string MigrationProvider = "playtest";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "playtest",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:playtest"],
        Description: "Playtest Mode Tier A: headless playtest runs of a project by agents, with a run store and notes; the VM runner is not bound yet.",
        Tags: ["agents", "coding"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        AddBazaarPlaytest(services);
    }

    /// <summary>Registers the runner, default settings, and a fail-closed default for every port that has no production binding.</summary>
    public static IServiceCollection AddBazaarPlaytest(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(new PlaytestSettings());
        services.TryAddSingleton<IPlaytestRunStore>(_ => throw Unbound(nameof(IPlaytestRunStore)));
        services.TryAddSingleton<IEngineHeadlessHost>(_ => throw Unbound(nameof(IEngineHeadlessHost)));
        services.TryAddSingleton<IProjectHasher>(_ => throw Unbound(nameof(IProjectHasher)));
        services.TryAddSingleton<IPlaytestNoteWriter>(_ => throw Unbound(nameof(IPlaytestNoteWriter)));
        services.TryAddSingleton<IPlaytestRunner, PlaytestRunner>();
        return services;
    }

    private static InvalidOperationException Unbound(string port) => new(
        $"Playtest port {port} has no production binding yet (docs/design/26-fun-systems.md section 7; docs/FEATURES.md). " +
        "Playtest cannot run until the host binds it.");
}

public static class PlaytestServiceCollectionExtensions
{
    public static IServiceCollection AddBazaarPlaytest(this IServiceCollection services) => PlaytestComponent.AddBazaarPlaytest(services);
}
