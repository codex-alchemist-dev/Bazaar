using Bazaar.Degradation;
using Bazaar.Server.GcReactions.Abstractions;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Sync;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.GcReactions;

/// <summary>
/// GC reactions and the typing signal as a Bazaar Component (docs/design/01 "Reactions", docs/design/02 "Reactions on the wire" and
/// "Typing signal"). It adds three wire handlers (<c>gc.react</c>, <c>gc.reactions</c>, <c>gc.typing</c>) over the GC log, which it
/// only reads and appends to through the log's own interfaces. Its SQL is the <c>gc_reactions</c> migration namespace, embedded in
/// <c>Bazaar.Server.GcReactions.Postgres</c> under <c>Sql/components/gc_reactions</c>. The Postgres store (<c>IGcReactionStore</c>) comes
/// from <c>AddBazaarGcReactionsPostgres</c>, so this assembly holds no Npgsql code. Limits bind from <c>Bazaar:GcReactions</c>.
/// </summary>
public sealed class GcReactionsComponent : ICdaxModule
{
    /// <summary>Migration namespace and history key for this component's SQL. Equals <see cref="ComponentManifest.MigrationNamespace"/>.</summary>
    public const string MigrationProvider = "gc_reactions";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "gc-reactions",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["gc"],
        SoftDependsOn: ["wire"],
        Provides: ["feature:gc-reactions", "feature:gc-typing"],
        Description: "GC reactions and typing signals, with wire handlers for adding reactions and reporting typing.",
        Tags: ["chat"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<Cdax.Settings.ISettingContribution, GcReactionSettingContribution>());
        services.TryAddSingleton(GcReactionsOptionsReader.Read(configuration.GetSection(GcReactionsOptions.SectionName)));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new SlidingRateLimiter(sp.GetRequiredService<TimeProvider>(), TimeSpan.FromMinutes(1)));
        services.TryAddSingleton(sp => new TypingTracker(sp.GetRequiredService<TimeProvider>()));
        // The live fan-out needs the wire. Without it only the push is skipped; the reaction and typing handlers still answer.
        services.TryAddSingleton(sp => new GcLiveBroadcaster(
            sp.GetOptional<IWireConnectionDirectory>("gc-reactions", "live"),
            sp.GetService<SyncOptions>() ?? new SyncOptions(),
            sp.GetRequiredService<TimeProvider>()));

        services.AddSingleton<IWireRequestHandler, GcReactHandler>();
        services.AddSingleton<IWireRequestHandler, GcReactionsHandler>();
        services.AddSingleton<IWireRequestHandler, GcTypingHandler>();
    }
}
