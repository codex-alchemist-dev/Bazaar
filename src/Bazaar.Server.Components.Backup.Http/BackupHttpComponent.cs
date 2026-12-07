using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Components.Backup.Http;

/// <summary>
/// The restore routes of doc 33 "Restore rules" and doc 48 sections 6 and 7 as a module. It registers the session registry and binds
/// <see cref="RestoreRouteOptions"/>. The host maps the routes with <c>MapBazaarRestoreRoutes</c> when this module is enabled. Without a
/// registered <c>IRestoreWizardFactory</c> every route answers 503, so enabling the module alone restores nothing.
/// </summary>
public sealed class BackupHttpComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "backup-restore-http",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["backup"],
        SoftDependsOn: ["wire"],
        Provides: ["backup:restore:http"],
        Description: "Owner-only HTTP routes for the restore wizard; answers 503 until a restore wizard factory is registered.",
        Tags: ["backup", "http"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, BackupHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(RestoreRouteOptions.SectionName);
        var options = new RestoreRouteOptions { InboxDirectory = section["InboxDirectory"] };
        if (TimeSpan.TryParse(section["FinishedRetention"], System.Globalization.CultureInfo.InvariantCulture, out var retention) && retention > TimeSpan.Zero)
        {
            options.FinishedRetention = retention;
        }

        if (int.TryParse(section["MaxEntries"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var max) && max > 0)
        {
            options.MaxEntries = max;
        }

        services.TryAddSingleton(options);
        services.TryAddSingleton<RestoreSessionRegistry>();
    }
}
