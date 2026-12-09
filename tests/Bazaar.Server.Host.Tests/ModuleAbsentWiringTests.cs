using Bazaar.Host.Endpoints;
using Bazaar.Server.Host.Composition;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// BAZAAR-COMPONENTS.md section 3 and doc 85 (modules are optional and uninstallable): a module that is switched off leaves no routes and no
/// hosted services, and everything else still composes (dependents degrade, they do not fail). Nothing is built, so no database is touched.
/// </summary>
public sealed class ModuleAbsentWiringTests
{
    /// <summary>
    /// Known debt, shrink to zero: components whose hosted service is still registered by host composition and not by the component.
    /// <c>blobs</c>: the host calls <c>AddBazaarBlobs</c> (read-access check) directly. <c>managed-postgres</c>: the host calls <c>AddBazaarManagedPostgres</c>
    /// before the component graph because the database connection is needed to start; it needs a bootstrap port (section 3.1) to move.
    /// </summary>
    private static readonly string[] _knownDebt = ["blobs", "managed-postgres"];

    private static ServiceCollection Compose(string? offId)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-test-" + Guid.NewGuid().ToString("N")),
            ["Bazaar:DevAuth:Enabled"] = "true",
            ["Bazaar:DevAuth:TokenSecret"] = "dev-secret-for-graph-test",
        };
        if (offId is not null)
        {
            settings["Cdax:Modules:" + offId + ":Enabled"] = "false";
        }

        var services = new ServiceCollection();
        services.AddBazaarHostApplication(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        return services;
    }

    [Fact]
    public void A_switched_off_leaf_module_contributes_no_routes_or_hosted_services_and_the_rest_still_composes()
    {
        var all = HostComponents.All;
        var hardDependedOn = all.SelectMany(c => c.Manifest.DependsOn).ToHashSet(StringComparer.Ordinal);
        var checkedAny = false;
        var failures = new List<string>();
        foreach (var component in all.Where(c => c.Manifest.Kind != ComponentKind.Kernel && c.Manifest.EnabledByDefault && !hardDependedOn.Contains(c.Manifest.Id)))
        {
            var assembly = component.GetType().Assembly;
            // A component that shares its assembly with another one cannot be told apart by assembly, so skip it.
            if (all.Count(c => c.GetType().Assembly == assembly) != 1)
            {
                continue;
            }

            var composed = Compose(component.Manifest.Id);
            var leaked = composed
                .Where(d => d.ServiceType == typeof(IHostedService) || d.ServiceType == typeof(IModuleEndpoints))
                .Where(d => d.ImplementationType?.Assembly == assembly)
                .Select(d => d.ImplementationType!.FullName)
                .ToList();
            if (leaked.Count > 0 && !_knownDebt.Contains(component.Manifest.Id))
            {
                failures.Add($"{component.Manifest.Id}: {string.Join(", ", leaked)}");
            }

            checkedAny = true;
        }

        Assert.True(checkedAny);
        Assert.True(failures.Count == 0, "Switched off but still registering:\n" + string.Join('\n', failures));
    }
}
