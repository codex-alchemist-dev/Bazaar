using Bazaar.Server.Company.Constitution;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Cdax.Core;

namespace Bazaar.Server.Host.Tests;

public sealed class ConstitutionComponentHostTests
{
    [Fact]
    public void Manifest_names_constitution_as_a_feature()
    {
        var manifest = ConstitutionComponent.ManifestDefinition;

        Assert.Equal("constitution", manifest.Id);
        Assert.Equal(ComponentKind.Feature, manifest.Kind);
    }

    [Fact]
    public void Host_ships_the_constitution_component()
    {
        Assert.Contains(HostComponents.All, c => c.Manifest.Id == "constitution");
    }

    [Fact]
    public void Host_migration_source_includes_the_constitution_namespace()
    {
        var source = HostMigrations.Source();

        Assert.Contains("constitution", source.Namespaces());
        Assert.Equal([1], source.Load("constitution").Select(f => f.Version).ToList());
    }
}
