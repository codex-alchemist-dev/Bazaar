using Bazaar.Host.Bootstrap;
using Bazaar.InstalledModules;
using Bazaar.Server.Host.Composition;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>The host bootstrap port (BAZAAR-COMPONENTS section 3.1, PROPOSED): the host calls implementers found in the distribution list.</summary>
public sealed class HostBootstrapRunnerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("host-bootstrap").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class Plain(string id) : ICdaxModule
    {
        public ComponentManifest Manifest { get; } = new(id, "1.0.0", ComponentKind.Feature, [], []);

        public void AddServices(IServiceCollection services, IConfiguration configuration)
        {
        }
    }

    private sealed class Recording(string id, List<string> calls, bool throws = false) : ICdaxModule, IHostBootstrap
    {
        public ComponentManifest Manifest { get; } = new(id, "1.0.0", ComponentKind.Feature, [], []);

        public void AddServices(IServiceCollection services, IConfiguration configuration)
        {
        }

        public void Bootstrap(HostBootstrapContext context)
        {
            calls.Add(id + ":" + string.Join(",", context.Manifests.Select(m => m.Id)));
            if (throws)
            {
                throw new InvalidOperationException("secret detail");
            }
        }
    }

    [Fact]
    public void Implementers_run_once_in_order_with_every_manifest_and_others_are_skipped()
    {
        var calls = new List<string>();
        var builder = WebApplication.CreateBuilder();

        builder.RunHostBootstrap([new Plain("a"), new Recording("b", calls), new Recording("c", calls)]);

        Assert.Equal(["b:a,b,c", "c:a,b,c"], calls);
    }

    [Fact]
    public void A_throwing_bootstrap_is_reported_by_code_and_does_not_stop_the_others()
    {
        var calls = new List<string>();
        var error = new StringWriter();
        var builder = WebApplication.CreateBuilder();

        builder.RunHostBootstrap([new Recording("bad", calls, throws: true), new Recording("good", calls)], error);

        Assert.Equal(2, calls.Count);
        var line = error.ToString();
        Assert.Contains("host_bootstrap_failed component=bad type=InvalidOperationException", line, StringComparison.Ordinal);
        Assert.DoesNotContain("secret detail", line, StringComparison.Ordinal);
    }

    [Fact]
    public void The_installed_modules_component_adds_the_install_set_and_the_shipped_manifests()
    {
        File.WriteAllText(Path.Combine(_dir, InstalledModulesFile.FileName), """{"revision":1,"modules":{"lucky":false}}""");
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Bazaar:InstalledModules:Path"] = Path.Combine(_dir, InstalledModulesFile.FileName);
        var component = new InstalledModulesComponent();

        builder.RunHostBootstrap([component, new Plain("lucky")]);

        Assert.False(CdaxModuleRegistration.IsEnabled(builder.Configuration, "lucky"));
        using var provider = builder.Services.BuildServiceProvider();
        Assert.Equal(["installed-modules", "lucky"], provider.GetRequiredService<ShippedModules>().Manifests.Select(m => m.Id).Order().ToArray());
    }
}
