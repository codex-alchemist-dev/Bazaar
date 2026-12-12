using Bazaar.Server.Modules.Health;
using Bazaar.Server.OpsFeed.Abstractions;
using Bazaar.Server.OpsPorts;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.OpsFeed;

/// <summary>
/// The producers for the resident TUI's log and event files (docs/design/58-server-tui.md work package 4c, "Feeds"): an <c>ILogger</c>
/// provider, the start and restart health events, and Kodo Fault and Recovery events. Off unless <c>Bazaar:Ops:Feed:Enabled</c> is true:
/// then nothing but the module health contract is registered. It writes through the OpsPorts writers and file locations, so the TUI's
/// readers see what it writes, and reads Kodo through its abstractions only.
/// </summary>
public sealed class OpsFeedComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ops-feed",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["kodo"],
        Provides: ["feature:ops-feed"],
        Description: "Writes the server log lines and health events the resident TUI shows, when switched on.",
        Tags: ["infrastructure", "observability"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = OpsFeedOptionsReader.FromConfiguration(configuration);
        if (!options.Enabled)
        {
            return;
        }

        var ports = OpsPortsOptions.FromConfiguration(configuration);
        services.TryAddSingleton(ports);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(options);
        services.TryAddSingleton(new OpsLogFileWriter(ports.LogFile));
        services.TryAddSingleton(new OpsEventFileWriter(ports.EventFile));
        services.AddSingleton<OpsFeedLogBuffer>();
        services.AddSingleton<ILoggerProvider>(sp =>
            new OpsFeedLoggerProvider(sp.GetRequiredService<OpsFeedLogBuffer>(), options.LogMinimumLevel, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<OpsFeedLogWriterService>();
        services.AddHostedService(sp => sp.GetRequiredService<OpsFeedLogWriterService>());
        services.AddSingleton<OpsFeedHealthService>();
        services.AddHostedService(sp => sp.GetRequiredService<OpsFeedHealthService>());
    }
}
