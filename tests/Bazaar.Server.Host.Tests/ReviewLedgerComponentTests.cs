using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.ReviewLedger;
using Bazaar.Server.ReviewLedger.Abstractions;
using Bazaar.Server.ReviewLedger.Postgres;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>Doc 11 peer review capture is composed by the host, and its Postgres store is the binding the host graph resolves.</summary>
public sealed class ReviewLedgerComponentTests
{
    [Fact]
    public void Manifests_name_the_feature_and_its_postgres_provider()
    {
        Assert.Equal("review-ledger", ReviewLedgerComponent.ManifestDefinition.Id);
        Assert.Equal(ComponentKind.Feature, ReviewLedgerComponent.ManifestDefinition.Kind);
        Assert.Equal(["feature:review-ledger"], ReviewLedgerComponent.ManifestDefinition.Provides);

        var postgres = ReviewLedgerPostgresComponent.ManifestDefinition;
        Assert.Equal("review-ledger-postgres", postgres.Id);
        Assert.Equal(ComponentKind.Provider, postgres.Kind);
        Assert.Empty(postgres.DependsOn);
        Assert.Equal(["review-ledger"], postgres.SoftDependsOn);
    }

    [Fact]
    public void Host_ships_both_review_ledger_components_after_the_feature_they_depend_on()
    {
        Assert.Single(HostComponents.All, c => c.Manifest.Id == "review-ledger");
        Assert.Single(HostComponents.All, c => c.Manifest.Id == "review-ledger-postgres");

        var order = ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)).Select(m => m.Id).ToList();
        Assert.True(order.IndexOf("review-ledger") < order.IndexOf("review-ledger-postgres"));
    }

    [Fact]
    public void The_host_graph_resolves_the_postgres_review_store_and_the_recorder()
    {
        const string dbEnv = "BAZAAR_HOST_REVIEW_LEDGER_TEST_DB";
        const string tokenEnv = "BAZAAR_HOST_REVIEW_LEDGER_TEST_TOKEN";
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

            // The in-memory store is only the module default. The host must bind the Postgres store, never the fallback.
            Assert.IsType<PgReviewStore>(host.Services.GetRequiredService<IReviewStore>());
            Assert.IsType<ReviewRecorder>(host.Services.GetRequiredService<IReviewRecorder>());
        }
        finally
        {
            Environment.SetEnvironmentVariable(dbEnv, null);
            Environment.SetEnvironmentVariable(tokenEnv, null);
        }
    }
}
