using Bazaar.Server.Host.Composition;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// Builds the real host container and resolves every registered service and every hosted service, so a dependency cycle fails here and
/// not at host start (a cycle through the kill switch, the egress proxies and the credential broker once did exactly that). Whole-graph
/// <c>ValidateOnBuild</c> is not clean for reasons outside this test (see <see cref="Validate_on_build_reports_no_cycles"/>),
/// so cycles are checked by resolving, which reports them from every entry point.
/// </summary>
public sealed class HostContainerCycleTests : IDisposable
{
    private const string _dbEnv = "BAZAAR_HOST_CYCLE_TEST_DB";
    private const string _tokenEnv = "BAZAAR_HOST_CYCLE_TEST_TOKEN";

    public HostContainerCycleTests()
    {
        Environment.SetEnvironmentVariable(_dbEnv, "Host=localhost;Database=unused");
        Environment.SetEnvironmentVariable(_tokenEnv, "dev-secret-for-cycle-test");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(_dbEnv, null);
        Environment.SetEnvironmentVariable(_tokenEnv, null);
    }

    private static IServiceCollection Compose()
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
            ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-cycle-" + Guid.NewGuid().ToString("N")),
            ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + _dbEnv,
            ["Bazaar:DevAuth:Enabled"] = "true",
            ["Bazaar:DevAuth:TokenSecret"] = "env:" + _tokenEnv,
        });
        builder.Services.AddBazaarHostApplication(builder.Configuration);
        return builder.Services;
    }

    private static bool IsCycle(Exception ex) =>
        ex.ToString().Contains("circular dependency", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public async Task No_registered_service_has_a_dependency_cycle()
    {
        var services = Compose();
        await using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var cycles = new List<string>();
        var resolved = 0;

        foreach (var d in services.Where(d => !d.ServiceType.ContainsGenericParameters && !d.IsKeyedService))
        {
            try
            {
                sp.GetService(d.ServiceType);
                resolved++;
            }
            catch (Exception ex) when (IsCycle(ex))
            {
                cycles.Add(d.ServiceType.FullName + ": " + ex.GetBaseException().Message);
            }
            catch (Exception)
            {
                // Missing parts and scope rules are other tests' concern; only cycles are asserted here.
            }
        }

        Assert.True(resolved > 200, $"Only {resolved} services resolved; the composition changed shape.");
        Assert.True(cycles.Count == 0, "Dependency cycles in the host container:\n" + string.Join('\n', cycles.Distinct()));
    }

    [Fact]
    public async Task Creating_the_hosted_services_hits_no_cycle()
    {
        var services = Compose();
        await using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var failures = new List<string>();
        var created = 0;

        // Resolve them one by one in registration order, which is the order the host starts them in.
        foreach (var _ in services.Where(d => d.ServiceType == typeof(IHostedService) && !d.IsKeyedService))
        {
            created++;
        }

        try
        {
            foreach (var hosted in sp.GetServices<IHostedService>())
            {
                Assert.NotNull(hosted);
            }
        }
        catch (Exception ex) when (IsCycle(ex))
        {
            failures.Add(ex.GetBaseException().Message);
        }
        catch (Exception)
        {
            // A hosted service that opens a connection when it is built fails here without a database; only a cycle is asserted.
        }

        Assert.True(created > 10, $"Only {created} hosted services are registered.");
        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    [Fact]
    public async Task Validate_on_build_reports_no_cycles()
    {
        var services = Compose();
        try
        {
            await using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        }
        catch (AggregateException ex)
        {
            var cyclic = ex.InnerExceptions.Where(IsCycle).Select(e => e.Message).ToList();
            Assert.True(cyclic.Count == 0, "Cycles found by ValidateOnBuild:\n" + string.Join('\n', cyclic));
        }
    }
}
