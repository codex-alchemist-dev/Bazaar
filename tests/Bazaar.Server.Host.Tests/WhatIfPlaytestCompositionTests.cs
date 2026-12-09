using Bazaar.Degradation;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Playtest;
using Bazaar.Server.Playtest.Abstractions;
using Bazaar.Server.Playtest.Postgres;
using Bazaar.Server.WhatIf;
using Bazaar.Server.WhatIf.Postgres;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// What If and Playtest (docs/design/26-fun-systems.md sections 3 and 7) are composed as Bazaar Components. Their stores are the
/// Postgres ones, and every port with no production binding fails closed at resolve time with a message that names the port.
/// </summary>
public sealed class WhatIfPlaytestCompositionTests
{
    [Fact]
    public void Host_ships_both_features_and_their_postgres_providers_after_the_feature()
    {
        var ids = HostComponents.All.Select(c => c.Manifest.Id).ToList();
        Assert.Single(ids, id => id == "what-if");
        Assert.Single(ids, id => id == "what-if-postgres");
        Assert.Single(ids, id => id == "what-if-host");
        Assert.Single(ids, id => id == "playtest");
        Assert.Single(ids, id => id == "playtest-postgres");

        var order = ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)).Select(m => m.Id).ToList();
        Assert.True(order.IndexOf("what-if") < order.IndexOf("what-if-postgres"));
        Assert.True(order.IndexOf("what-if") < order.IndexOf("what-if-host"));
        Assert.True(order.IndexOf("playtest") < order.IndexOf("playtest-postgres"));
    }

    [Fact]
    public void Host_migration_source_includes_the_what_if_and_playtest_namespaces()
    {
        var namespaces = HostMigrations.Source().Namespaces();

        Assert.Contains("what_if", namespaces);
        Assert.Contains("playtest", namespaces);
    }

    [Fact]
    public void The_host_graph_resolves_the_postgres_stores_and_fails_closed_on_the_unbound_ports()
    {
        const string dbEnv = "BAZAAR_HOST_WHATIF_TEST_DB";
        const string tokenEnv = "BAZAAR_HOST_WHATIF_TEST_TOKEN";
        Environment.SetEnvironmentVariable(dbEnv, "Host=localhost;Database=unused");
        Environment.SetEnvironmentVariable(tokenEnv, "dev-secret-for-graph-test");
        try
        {
            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-test-" + Guid.NewGuid().ToString("N")),
                ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + dbEnv,
                ["Bazaar:DevAuth:Enabled"] = "true",
                ["Bazaar:DevAuth:TokenSecret"] = "env:" + tokenEnv,
            });
            builder.Services.AddBazaarHostApplication(builder.Configuration);
            using var host = builder.Build();

            // The stores are bound by the Postgres components; no connection is opened until a store is used.
            Assert.IsType<PostgresWhatIfRunStore>(host.Services.GetRequiredService<IWhatIfRunStore>());
            Assert.IsType<PostgresPlaytestRunStore>(host.Services.GetRequiredService<IPlaytestRunStore>());

            // The fork source and the report sink are bound by the What If host component (Time Machine and the GC log).
            Assert.IsType<Bazaar.Server.WhatIf.Host.TimeMachineForkSource>(host.Services.GetRequiredService<IWhatIfForkSource>());
            Assert.IsType<Bazaar.Server.WhatIf.Host.GcWhatIfReportSink>(host.Services.GetRequiredService<IWhatIfReportSink>());

            // The engine and the runner are built only once their unbound ports are bound by a host; until then they refuse by name.
            var engine = Assert.Throws<PartUnavailableException>(() => host.Services.GetRequiredService<WhatIfEngine>());
            Assert.Contains("ISandboxRunner", engine.Message, StringComparison.Ordinal);
            var runner = Assert.Throws<InvalidOperationException>(() => host.Services.GetRequiredService<IPlaytestRunner>());
            Assert.Contains("IEngineHeadlessHost", runner.Message, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(dbEnv, null);
            Environment.SetEnvironmentVariable(tokenEnv, null);
        }
    }
}
