using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.WhatIf.Postgres;

/// <summary>
/// The What If Postgres provider (kind Provider). Its AddServices binds the Postgres run store, replacing the fail-closed default, so the
/// host composes the store through this component. The <c>what_if</c> SQL is embedded in this project and read by the host's migration source.
/// </summary>
public sealed class WhatIfPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "what-if-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["what-if"],
        Provides: ["feature:what-if-postgres"],
        Description: "Postgres provider for the What If run store, replacing the fail-closed default.",
        Tags: ["company", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarWhatIfPostgres(ReadQuota(configuration.GetSection("Bazaar:WhatIf:Host")));
    }

    internal static SandboxQuotaSettings ReadQuota(IConfiguration section)
    {
        var d = new SandboxQuotaSettings();
        var windows = section.GetSection("AllowedWindows").GetChildren()
            .Select(c => Enum.TryParse<WorkLifeWindow>(c.Value, ignoreCase: true, out var w) ? (WorkLifeWindow?)w : null)
            .OfType<WorkLifeWindow>().ToHashSet();
        return new SandboxQuotaSettings
        {
            // An empty list in the configuration keeps the default; a list with unknown names keeps only the known ones.
            AllowedWindows = windows.Count > 0 ? windows : d.AllowedWindows,
            MaxBranchesPerDay = int.TryParse(section["MaxBranchesPerDay"], out var n) && n >= 0 ? n : d.MaxBranchesPerDay,
        };
    }
}
