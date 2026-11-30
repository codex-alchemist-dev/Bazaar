using Bazaar.Install.Trust;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Install.Postgres.Tests;

public sealed class ComponentTests
{
    [Fact]
    public void The_manifest_is_a_dependency_free_provider()
    {
        var manifest = new InstallPostgresComponent().Manifest;

        Assert.Equal("install-postgres", manifest.Id);
        Assert.Equal("0.1.0", manifest.Version);
        Assert.Equal(Cdax.Core.ComponentKind.Provider, manifest.Kind);
        Assert.Empty(manifest.DependsOn);
        Assert.Equal(["provider:install-postgres"], manifest.Provides);
    }

    [Fact]
    public void The_component_replaces_an_earlier_in_memory_registration()
    {
        using var source = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var services = new ServiceCollection()
            .AddSingleton(source)
            .AddSingleton<ITrustedKeyStore>(new InMemoryTrustedKeyStore());

        new InstallPostgresComponent().AddServices(services, new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();
        Assert.IsType<PostgresTrustedKeyStore>(provider.GetRequiredService<ITrustedKeyStore>());
    }

    [Fact]
    public void A_host_fallback_registered_after_the_component_does_not_win()
    {
        using var source = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var services = new ServiceCollection().AddSingleton(source);

        new InstallPostgresComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.TryAddSingleton<ITrustedKeyStore>(new InMemoryTrustedKeyStore());

        using var provider = services.BuildServiceProvider();
        Assert.IsType<PostgresTrustedKeyStore>(provider.GetRequiredService<ITrustedKeyStore>());
    }

    [Fact]
    public void Adding_services_null_checks_its_arguments()
    {
        var component = new InstallPostgresComponent();

        Assert.Throws<ArgumentNullException>(() => component.AddServices(null!, new ConfigurationBuilder().Build()));
        Assert.Throws<ArgumentNullException>(() => component.AddServices(new ServiceCollection(), null!));
    }
}
