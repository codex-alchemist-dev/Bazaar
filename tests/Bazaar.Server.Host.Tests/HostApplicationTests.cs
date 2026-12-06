using Bazaar.Approvals;
using Bazaar.Sanitization;
using Bazaar.Server.AccountApproval;
using Bazaar.Server.AccountApproval.Abstractions;
using Bazaar.Server.AccountApproval.OwnerQueue;
using Bazaar.Server.AccountApproval.Postgres;
using Bazaar.Server.GitHub.Adapter;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Portability;
using Bazaar.Server.Portability.Postgres;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Approvals.Db;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Wire.Sync;
using Cdax.Portability;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Host.Tests;

public sealed class HostApplicationTests(MigratedGraphDb db) : IClassFixture<MigratedGraphDb>
{
    /// <summary>
    /// The runnable app needs the GC notify source and the wire endpoint. Program.cs once registered a reader of them without
    /// them, and the host failed at start; this resolves the same graph Program.cs builds, so that regression fails here.
    /// </summary>
    [Fact]
    public async Task The_full_host_graph_resolves()
    {
        const string dbEnv = "BAZAAR_HOST_APP_TEST_DB";
        const string tokenEnv = "BAZAAR_HOST_APP_TEST_TOKEN";
        Assert.SkipWhen(MigratedGraphDb.Unsupported, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        Environment.SetEnvironmentVariable(dbEnv, db.ConnectionString);
        Environment.SetEnvironmentVariable(tokenEnv, "dev-secret-for-graph-test");
        try
        {
            // A real host builder, not a bare container: the startup sequence needs IHostApplicationLifetime. Build does not start it.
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
            using var host = builder.Build();
            var sp = host.Services;

            Assert.NotNull(sp.GetRequiredService<IGcNotificationSource>());
            Assert.IsType<PostgresImportJobStore>(sp.GetRequiredService<IImportJobStore>());
            // The neutral owner-signed merge gate and the one verifier it shares with the kill switch are live in the host graph (doc 52).
            Assert.NotNull(sp.GetRequiredService<Bazaar.Server.Git.Merge.IOwnerSignedMergeGate>());
            Assert.NotNull(sp.GetRequiredService<IOwnerSignatureVerifier>());
            // The Talent tool-grant routes need the owner verifier, the Postgres stores and the approver to resolve from the host graph (doc 25, doc 32 5a).
            Assert.NotNull(sp.GetRequiredService<Bazaar.Server.TalentPool.Component.TalentToolGrantApprover>());
            Assert.NotNull(sp.GetRequiredService<Bazaar.Server.TalentPool.ITalentToolGrantApproval>());
            // The pending-grants route reads the store and the hire state directly, so it does not need the Council service, which the host does not register yet.
            Assert.NotNull(sp.GetRequiredService<Bazaar.Server.TalentPool.ITalentTemplateStore>());
            Assert.NotNull(sp.GetRequiredService<Bazaar.Server.Council.Hiring.IHireDecisionStore>());

            // Account approval: the owner hand-off reaches the durable approval store and the shared request cap.
            Assert.IsType<PostgresAccountApprovalStore>(sp.GetRequiredService<IAccountApprovalStore>());
            Assert.IsType<PostgresApprovalStore>(sp.GetRequiredService<IApprovalStore>());
            Assert.IsType<OwnerApprovalEnqueuer>(sp.GetRequiredService<IOwnerApprovalEnqueuer>());
            Assert.IsType<OwnerQueueApprovalHandOff>(sp.GetRequiredService<IOwnerApprovalHandOff>());
            Assert.NotNull(sp.GetRequiredService<ApprovalService>());
            Assert.NotNull(sp.GetRequiredService<AccountApprovalService>());
            Assert.NotNull(sp.GetRequiredService<SiteAccessService>());
            Assert.Same(sp.GetRequiredService<IRateBucketStore>(), sp.GetRequiredService<IRateBucketStore>());

            // The module host (doc 48 section 1) is in the graph and fails closed: the install owner-approval module replaces the deny-all default
            // with the owner-key verifier, which refuses every signature until an owner key is enrolled.
            Assert.NotNull(sp.GetRequiredService<Bazaar.Server.ModuleHost.ModuleActivationHost>());
            Assert.IsType<Bazaar.Install.OwnerApproval.OwnerKeyApprovalVerifier>(sp.GetRequiredService<Bazaar.Install.Abstractions.IOwnerApprovalVerifier>());
            Assert.Contains(sp.GetServices<IHostedService>(), service => service is Bazaar.Server.ModuleHost.ModuleActivationHostedService);
            Assert.Contains(sp.GetServices<IHostedService>(), service => service is Bazaar.Server.ModuleHost.ModuleHealthPoller);
            // The display, density and browser pool components (doc 59) are in the graph; DisplayCompositionTests proves they refuse by default.
            Assert.NotNull(sp.GetRequiredService<Bazaar.Server.VmDisplay.Abstractions.IGuestDisplay>());
            Assert.NotNull(sp.GetRequiredService<Bazaar.Server.VmDensity.Abstractions.IDensityGovernor>());
            Assert.NotNull(sp.GetRequiredService<Bazaar.Server.BrowserPool.Abstractions.IBrowserPool>());
        }
        finally
        {
            Environment.SetEnvironmentVariable(dbEnv, null);
            Environment.SetEnvironmentVariable(tokenEnv, null);
        }
    }

    /// <summary>
    /// The Psych Ward and Lucky use the sanitizer abstractions only. The host supplies the one implementation whether or not the
    /// fun-systems component (now Sidewalk only) is enabled, because the Psych Ward is always composed.
    /// </summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData("false", true)]
    public void The_sanitizer_is_registered_for_the_psych_ward_regardless_of_fun_systems(string? funEnabled, bool expected)
    {
        const string dbEnv = "BAZAAR_HOST_APP_TEST_DB";
        const string tokenEnv = "BAZAAR_HOST_APP_TEST_TOKEN";
        Environment.SetEnvironmentVariable(dbEnv, "Host=localhost;Database=unused");
        Environment.SetEnvironmentVariable(tokenEnv, "dev-secret-for-graph-test");
        try
        {
            var values = new Dictionary<string, string?>
            {
                ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
                ["Bazaar:Host:DataRoot"] = Path.GetTempPath(),
                ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + dbEnv,
                ["Bazaar:DevAuth:Enabled"] = "true",
                ["Bazaar:DevAuth:TokenSecret"] = "env:" + tokenEnv,
            };
            if (funEnabled is not null)
            {
                values["Cdax:Modules:fun-systems:Enabled"] = funEnabled;
                // Lucky runs also need the sanitizer, so it is switched off with the fun systems.
                values["Cdax:Modules:" + Bazaar.Lucky.LuckyComponent.ManifestDefinition.Id + ":Enabled"] = funEnabled;
                // Every module that depends on Lucky (Lucky Kanban, the Postgres store and so on) goes off with it.
                var luckyId = Bazaar.Lucky.LuckyComponent.ManifestDefinition.Id;
                foreach (var dependent in HostComponents.All.Where(c => c.Manifest.DependsOn.Contains(luckyId)))
                {
                    values["Cdax:Modules:" + dependent.Manifest.Id + ":Enabled"] = funEnabled;
                }
            }

            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
            builder.Configuration.AddInMemoryCollection(values);
            builder.Services.AddBazaarHostApplication(builder.Configuration);
            builder.Services.ReplaceKekProviderWithTestKek();
            using var host = builder.Build();

            Assert.Equal(expected, host.Services.GetService<ITextSanitizer>() is not null);
        }
        finally
        {
            Environment.SetEnvironmentVariable(dbEnv, null);
            Environment.SetEnvironmentVariable(tokenEnv, null);
        }
    }
}
