using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Archive;

/// <summary>
/// The Archive cold-storage module (doc 25 "Archive cold storage"). Settings: <c>Bazaar:Archive:Root</c> (the bundle directory; defaults to <c>archive</c> under <c>Bazaar:Host:DataRoot</c>)
/// and <c>Bazaar:Archive:SegmentMaxRecords</c> (default 5000). Sources and restore targets come from the modules that own the data.
/// </summary>
public sealed class ArchiveComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "archive",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["archive:cold-storage", "archive:search"],
        Description: "Cold storage for old records, packed into segment bundles on disk, with search over the archived data.",
        Tags: ["storage", "search", "data"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        var section = configuration.GetSection("Bazaar:Archive");
        var max = int.TryParse(section["SegmentMaxRecords"], out var m) && m is >= 1 and <= 1_000_000 ? m : new ArchiveOptions().SegmentMaxRecords;
        services.AddSingleton(new ArchiveOptions(max));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IArchiveSearchIndex, InMemoryArchiveSearchIndex>();
        // Default: an "archive" folder under the host data root, which backup (doc 33) and data-folder encryption (doc 63) cover.
        var dataRoot = configuration["Bazaar:Host:DataRoot"];
        var root = section["Root"] ?? (string.IsNullOrWhiteSpace(dataRoot) ? null : Path.Combine(dataRoot, "archive"));
        if (!string.IsNullOrWhiteSpace(root))
        {
            services.TryAddSingleton<IArchiveStore>(_ => new DirectoryArchiveStore(root));
        }

        services.AddSingleton<ArchiveVerifier>();
        // A factory, so service validation on build (Development) does not require a single IArchiveSource: the host archives per owner
        // through IArchiveSourceFactory (ArchiveRoutes), and a source is only required when a caller resolves this singleton directly.
        services.AddSingleton(sp => new ColdArchiver(
            sp.GetRequiredService<IArchiveSource>(),
            sp.GetRequiredService<IArchiveStore>(),
            sp.GetService<IArchiveSearchIndex>(),
            sp.GetRequiredService<ArchiveOptions>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ArchiveRestorer>();
        services.AddSingleton(sp => new ArchiveIndexRebuilder(
            sp.GetRequiredService<IArchiveStore>(), sp.GetRequiredService<ArchiveVerifier>(), sp.GetRequiredService<IArchiveSearchIndex>()));
    }
}
