using Cdax.Core;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.HardwareProbe.Postgres.Tests;

/// <summary>The provider's manifest and how it replaces the process-local store.</summary>
public class ManifestAndRegistrationTests
{
    [Fact]
    public void The_manifest_is_an_optional_provider_that_depends_on_the_hardware_probe()
    {
        var m = HardwareProbePostgresComponent.ManifestDefinition;

        Assert.Equal("hardware-probe-postgres", m.Id);
        Assert.Equal(ComponentKind.Provider, m.Kind);
        Assert.True(m.EnabledByDefault);
        Assert.Empty(m.DependsOn);
        Assert.Equal(["hardware-probe"], m.SoftDependsOn);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.Tags!);
    }

    [Fact]
    public void The_postgres_store_replaces_the_process_local_default_in_either_registration_order()
    {
        using var data = NpgsqlDataSource.Create("Host=localhost");

        var before = new ServiceCollection().AddSingleton(data);
        before.AddSingleton<IHardwareProfileStore, ProcessLocalHardwareProfileStore>();
        before.AddBazaarHardwareProbePostgres();

        var after = new ServiceCollection().AddSingleton(data);
        after.AddBazaarHardwareProbePostgres();
        after.TryAddProcessLocalDefault();

        using var a = before.BuildServiceProvider();
        using var b = after.BuildServiceProvider();
        Assert.IsType<PostgresHardwareProfileStore>(a.GetRequiredService<IHardwareProfileStore>());
        Assert.IsType<PostgresHardwareProfileStore>(b.GetRequiredService<IHardwareProfileStore>());
    }
}

internal static class TestRegistrations
{
    public static void TryAddProcessLocalDefault(this IServiceCollection services) =>
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<IHardwareProfileStore, ProcessLocalHardwareProfileStore>(services);
}
