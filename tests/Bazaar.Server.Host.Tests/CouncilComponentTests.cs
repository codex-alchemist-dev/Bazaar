using System.Text.Json;
using Bazaar.Server.Council;
using Bazaar.Server.Council.Data;
using Bazaar.Server.Council.Hosting;
using Bazaar.Server.Council.Postgres;
using Bazaar.Server.Council.Service;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Settings;
using Cdax.Core;
using Cdax.Database;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Host.Tests;

public sealed class CouncilComponentTests
{
    [Fact]
    public void Manifest_names_council_depending_on_gc_with_a_soft_vault_dependency()
    {
        var manifest = CouncilComponent.ManifestDefinition;

        Assert.Equal("council", manifest.Id);
        Assert.Equal(ComponentKind.Feature, manifest.Kind);
        Assert.Equal(["gc"], manifest.DependsOn);
        Assert.Equal(["vault"], manifest.Soft);
        Assert.Equal("council", manifest.MigrationNamespace);
    }

    [Fact]
    public void Host_ships_the_council_component_after_gc_and_its_migrations_are_in_the_source()
    {
        Assert.Single(HostComponents.All, c => c.Manifest.Id == "council");
        var order = ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)).Select(m => m.Id).ToList();
        Assert.True(order.IndexOf("gc") < order.IndexOf("council"));

        var source = HostMigrations.Source();
        Assert.Contains("council", source.Namespaces());
        Assert.Equal([1, 2, 3, 4], source.Load("council").Select(f => f.Version).ToList());
    }

    [Fact]
    public void The_host_graph_resolves_the_council_service_and_store()
    {
        const string dbEnv = "BAZAAR_HOST_COUNCIL_TEST_DB";
        const string tokenEnv = "BAZAAR_HOST_COUNCIL_TEST_TOKEN";
        Environment.SetEnvironmentVariable(dbEnv, "Host=localhost;Database=unused");
        Environment.SetEnvironmentVariable(tokenEnv, "dev-secret-for-graph-test");
        try
        {
            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
                ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-test-" + Guid.NewGuid().ToString("N")),
                ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + dbEnv,
                ["Bazaar:DevAuth:Enabled"] = "true",
                ["Bazaar:DevAuth:TokenSecret"] = "env:" + tokenEnv,
            });
            builder.Services.AddBazaarHostApplication(builder.Configuration);
            builder.Services.ReplaceKekProviderWithTestKek();
            // The options provider reads council.* when the service is first used; the graph test has no database, so it reads defaults.
            builder.Services.Replace(ServiceDescriptor.Singleton<ISettingStore>(new DefaultsSettingStore()));
            using var host = builder.Build();

            // The service builds on first use (the settings read waits for the data volume guard), so the graph holds a lazy wrapper.
            Assert.NotNull(host.Services.GetRequiredService<ICouncilService>());
            Assert.IsType<CouncilStore>(host.Services.GetRequiredService<ICouncilStore>());
            Assert.IsType<CouncilGcEventsAdapter>(host.Services.GetRequiredService<ICouncilGcEvents>());
            Assert.IsType<PgGcMembershipAdapter>(host.Services.GetRequiredService<IGcMembership>());
            Assert.IsType<PersonKeyCouncilReasoningCipher>(host.Services.GetRequiredService<ICouncilReasoningCipher>());
        }
        finally
        {
            Environment.SetEnvironmentVariable(dbEnv, null);
            Environment.SetEnvironmentVariable(tokenEnv, null);
        }
    }

    private sealed class DefaultsSettingStore : ISettingStore
    {
        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) => Task.FromResult(key.Default);

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
