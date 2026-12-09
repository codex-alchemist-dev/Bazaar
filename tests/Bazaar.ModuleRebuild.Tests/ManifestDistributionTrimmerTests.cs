using System.Reflection;
using Bazaar.Distribution;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Bazaar.ModuleRebuild.Tests;

public sealed class ManifestDistributionTrimmerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trim").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    public abstract class FakeModule(string id, ComponentKind kind = ComponentKind.Feature, params string[] dependsOn) : ICdaxModule
    {
        public ComponentManifest Manifest { get; } = new(id, "1.0.0", kind, dependsOn, []);

        public void AddServices(IServiceCollection services, IConfiguration configuration)
        {
        }
    }

    public sealed class CoreModule() : FakeModule("t-core", ComponentKind.Kernel);

    public sealed class LuckyModule() : FakeModule("t-lucky");

    public sealed class LuckyHttpModule() : FakeModule("t-lucky-http", ComponentKind.Adapter, "t-lucky");

    private string Write()
    {
        var assembly = Assembly.GetExecutingAssembly().GetName().Name!;
        var entries = new[] { typeof(CoreModule), typeof(LuckyModule), typeof(LuckyHttpModule) }
            .Select(t => new DistributionEntry(t.FullName!, assembly)).ToList();
        var path = Path.Combine(_dir, "distribution.json");
        File.WriteAllText(path, new DistributionManifest("bazaar-server", entries).ToJson());
        return path;
    }

    private static string[] Types(string json) => DistributionManifest.Parse(json).Entries.Select(e => e.Type.Split('+')[^1]).ToArray();

    [Fact]
    public void An_uninstalled_module_is_not_in_the_trimmed_manifest_and_the_kernel_always_is()
    {
        var json = new ManifestDistributionTrimmer(Write()).Trim([]);
        Assert.Equal(["CoreModule"], Types(json));
    }

    [Fact]
    public void A_selected_module_stays_and_reinstalling_restores_the_full_set()
    {
        var trimmer = new ManifestDistributionTrimmer(Write());
        Assert.Equal(["CoreModule", "LuckyModule"], Types(trimmer.Trim(["t-lucky"])));
        Assert.Equal(["CoreModule", "LuckyModule", "LuckyHttpModule"], Types(trimmer.Trim(["t-lucky", "t-lucky-http"])));
    }

    [Fact]
    public void A_trim_that_leaves_a_hard_dependency_out_is_refused()
    {
        var trimmer = new ManifestDistributionTrimmer(Write());
        var ex = Assert.Throws<InvalidOperationException>(() => trimmer.Trim(["t-lucky-http"]));
        Assert.Contains("t-lucky-http needs t-lucky", ex.Message);
    }
}
