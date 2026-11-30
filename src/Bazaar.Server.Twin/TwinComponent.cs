using Bazaar.Server.Projects;
using Bazaar.Server.Twin.Prose;
using Bazaar.Server.Vault.Access;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Twin;

/// <summary>
/// The Digital Twin (docs/design/25-company-systems-knowledge.md, Digital Twin row and work package 3 and 4) as a Bazaar Component.
/// It holds the <c>twin_facts</c> index port, the pane payload producer for <c>bazaar.twin</c> and the route that serves it.
/// Host composition is the only caller of <see cref="AddServices"/>.
/// </summary>
/// <remarks>
/// Vault and Projects are soft dependencies. With <c>Bazaar:Twin:VaultRepoPath</c> set, generated pages are read from that Vault
/// checkout; without it the pane has no pages. With the Projects module present the pane shows project titles, otherwise slugs.
/// The fact index store is not registered here: <c>AddBazaarTwinPostgres</c> registers the Postgres store, and a host with no database has no Twin fact store (no in-memory stand-in is registered in production). Prose is written in a reader session through the prose port
/// (doc 15), not here.
/// </remarks>
public sealed class TwinComponent : ICdaxModule
{
    /// <summary>Configuration section for this module.</summary>
    public const string SectionName = "Bazaar:Twin";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "twin",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:twin"],
        SoftDependsOn: ["vault", "projects"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var repoPath = configuration.GetSection(SectionName)["VaultRepoPath"];

        services.TryAddSingleton<ITwinPageReader>(_ =>
            string.IsNullOrWhiteSpace(repoPath) ? new NoTwinPageReader() : new VaultTwinPageReader(repoPath));
        services.TryAddSingleton<ITwinProjectTitles>(sp =>
            sp.GetService<IProjectStore>() is { } projects ? new ProjectStoreTitles(projects) : new NoTwinProjectTitles());
        services.TryAddSingleton(sp => new TwinFactExtractor(sp.GetService<TimeProvider>()));
        // One producer per extractor (doc 25 WP3). Each yields nothing until the module that owns its source registers the port.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITwinFactProducer>(sp =>
            new RepoDependencyFactProducer(sp.GetRequiredService<TwinFactExtractor>(), sp.GetService<ITwinRepoFileSource>())));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITwinFactProducer>(sp =>
            new PullRequestStateFactProducer(sp.GetRequiredService<TwinFactExtractor>(), sp.GetService<ITwinPullRequestEventSource>())));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITwinFactProducer>(sp =>
            new CiRunFactProducer(sp.GetRequiredService<TwinFactExtractor>(), sp.GetService<ITwinCiRunSource>())));
        services.TryAddSingleton<ITwinFactSource>(sp => new StoreTwinFactSource(sp.GetRequiredService<ITwinFactStore>()));
        services.TryAddSingleton(sp => ReadRebuildOptions(configuration));
        services.TryAddSingleton<ITwinBuilder>(sp => new TwinBuilder(
            sp.GetRequiredService<ITwinFactStore>(),
            sp.GetServices<ITwinFactProducer>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<TwinBuilder>>()));
        services.TryAddSingleton(sp => new TwinRebuildCoordinator(
            sp.GetRequiredService<ITwinFactStore>(),
            sp.GetRequiredService<ITwinBuilder>(),
            sp.GetRequiredService<TwinRebuildOptions>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetService<Microsoft.Extensions.Logging.ILogger<TwinRebuildCoordinator>>()));
        services.TryAddSingleton<ITwinChangeSignal>(sp => sp.GetRequiredService<TwinRebuildCoordinator>());
        services.AddHostedService(sp => new TwinRebuildService(sp.GetRequiredService<TwinRebuildCoordinator>()));
        services.TryAddSingleton<ITwinPane>(sp => new TwinPaneService(
            sp.GetRequiredService<ITwinFactStore>(),
            sp.GetRequiredService<ITwinPageReader>(),
            sp.GetRequiredService<ITwinProjectTitles>(),
            sp.GetService<IProjectMembership>()));
    }

    /// <summary>Rebuild timing from <c>Bazaar:Twin:KanbanDebounceMinutes</c> (default 10) and <c>Bazaar:Twin:FullRebuildDays</c> (default 7). A bad or non-positive value falls back to the default.</summary>
    public static TwinRebuildOptions ReadRebuildOptions(IConfiguration configuration)
    {
        var defaults = new TwinRebuildOptions();
        var section = configuration.GetSection(SectionName);
        var debounce = double.TryParse(section["KanbanDebounceMinutes"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var m) && m is > 0 and <= 1440
            ? TimeSpan.FromMinutes(m) : defaults.KanbanDebounce;
        var full = double.TryParse(section["FullRebuildDays"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d is > 0 and <= 365
            ? TimeSpan.FromDays(d) : defaults.FullRebuildInterval;
        return new TwinRebuildOptions(debounce, full);
    }
}
