using System.Text.Json;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Constellation.MemoryTools;
using Bazaar.Server.Constellation.Tiles;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Setup;
using Bazaar.Server.Setup.Vault;
using Bazaar.Setup.Naming;
using Bazaar.Testing.Postgres;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// A fresh install gets a default Vault from setup (docs/design/45-onboarding.md step 13a, PROPOSED): no <c>Memory:Vault:*</c> and no
/// <c>Constellation:VaultId</c> are configured by hand, one setup apply runs against a real database, and after the host restarts an agent's
/// <c>memory_store</c> call lands in the Vault and shows up in the Constellation graph. Nothing is faked.
/// </summary>
public sealed class DefaultVaultFreshInstallEndToEndTests
{
    private const string _dbEnv = "BAZAAR_HOST_DEFVAULT_TEST_DB";
    private const string _tokenEnv = "BAZAAR_HOST_DEFVAULT_TEST_TOKEN";
    private static readonly Guid _agent = Guid.Parse("00000000-0000-0000-0000-00000000c0de");

    private const string _plan = """
        {"schemaVersion":1,"install":{"companyName":"Example","companySlug":"example"},
         "custody":{"kekProvider":"env","kekRef":"env:BAZAAR_HOST_DEFVAULT_TEST_KEK"},
         "owner":{"displayName":"Owner"},"backups":{"acknowledgeNoTarget":true},"company":{"source":"blank"}}
        """;

    private static async Task<long> CountAsync(NpgsqlDataSource ds, string sql, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand(sql);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static IConfiguration Configuration(string dataRoot) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
            ["Bazaar:Host:DataRoot"] = dataRoot,
            ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + _dbEnv,
            ["Bazaar:DevAuth:Enabled"] = "true",
            ["Bazaar:DevAuth:TokenSecret"] = "env:" + _tokenEnv,
            ["Memory:Batch:IdleSeconds"] = "1",
            ["Memory:Batch:TickSeconds"] = "1",
        }.WithMount(dataRoot))
        .AddKekHostConfig()
        .Build();

    private static IHost Host(IConfiguration configuration)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Configuration.AddConfiguration(configuration);
        builder.Services.AddBazaarHostApplication(builder.Configuration);
        return builder.Build();
    }

    [Fact]
    public async Task One_setup_apply_gives_a_fresh_install_a_vault_where_an_agents_memory_reaches_the_Constellation_graph()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("hostdefvault", (_, _) => Task.CompletedTask, ct);
        var dataRoot = Path.Combine(Path.GetTempPath(), "bazaar-host-defvault-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataRoot);
        Environment.SetEnvironmentVariable(_dbEnv, db.ConnectionString);
        Environment.SetEnvironmentVariable(_tokenEnv, "dev-secret-for-default-vault-test");
        Environment.SetEnvironmentVariable("BAZAAR_HOST_DEFVAULT_TEST_KEK", Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
        try
        {
            // Install: no Vault key is configured anywhere.
            var fresh = Configuration(dataRoot);
            Assert.Null(fresh["Memory:Vault:RepoPath"]);
            Assert.Null(fresh["Constellation:VaultId"]);
            var output = new StringWriter();
            Assert.True(0 == await MigrateSubcommand.RunAsync([], output, fresh, ct), output.ToString());

            // One apply, through the host's own steps and applier.
            using (var setup = Host(fresh))
            {
                var loaded = SetupPlanLoader.Load(_plan, Bazaar.Server.Setup.Host.RegistrySetupSettingCatalog.Known, BazaarSetupNaming.Options);
                Assert.True(loaded.ExitCode == SetupExitCode.Ok, string.Join("; ", loaded.Issues.Select(i => i.Path + ": " + i.Message)));
                var applied = await setup.Services.GetRequiredService<SetupApplier>().ApplyAsync(
                    new SetupApplyRequest(loaded.Plan!, loaded.PlanHash!, SetupEntryPath.Cli, "operator-test"), ct);
                Assert.True(applied.ExitCode == SetupExitCode.Ok, string.Join("; ", applied.Issues.Select(i => i.Path + ": " + i.Message)));
                Assert.Contains(DefaultVaultStep.StepId, applied.AppliedStepIds);
            }

            Assert.True(File.Exists(DefaultVaultHostConfig.PathFor(dataRoot)));
            Assert.Equal(1L, await CountAsync(db.DataSource, "SELECT count(*) FROM vault_docs WHERE type = 'constitution'", ct));

            // Restart: the host reads the file setup wrote.
            var restarted = Configuration(dataRoot);
            Assert.Equal(SealedVaultTestRig.VaultPath(dataRoot), restarted["Memory:Vault:RepoPath"]);
            Assert.False(string.IsNullOrEmpty(restarted["Constellation:VaultId"]));
            using var host = Host(restarted);
            var sp = host.Services;

            var args = JsonSerializer.Serialize(new { scope = "private", kind = "procedural", title = "Retry with backoff", body = "Retry a flaky call three times, waiting longer each time." });
            var result = await sp.GetRequiredService<IToolDispatcher>().InvokeAsync(
                new ToolDispatchRequest(_agent, Guid.NewGuid(), Guid.NewGuid(), Bazaar.Server.Agents.TurnRole.Actor, new ModelToolCall("c1", MemoryToolNames.Store, args), Idempotent: false), ct);
            Assert.Equal(ToolDispatchOutcome.Executed, result.Outcome);

            var flusher = sp.GetServices<IHostedService>().OfType<MemoryBatchFlusher>().Single();
            await flusher.StartAsync(ct);
            try
            {
                var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
                while (await CountAsync(db.DataSource, "SELECT count(*) FROM constellation_memory_revision WHERE is_active", ct) == 0)
                {
                    Assert.True(DateTimeOffset.UtcNow < deadline, "The memory write did not reach the memory graph in 60 seconds.");
                    await Task.Delay(100, ct);
                }
            }
            finally
            {
                await flusher.StopAsync(CancellationToken.None);
            }

            var graph = await sp.GetRequiredService<IConstellationGraphSource>().GetSnapshotAsync(ct);
            Assert.NotEmpty(graph.Nodes);
            Assert.Single(Directory.GetFiles(Path.Combine(SealedVaultTestRig.VaultPath(dataRoot), "agents", _agent.ToString("D"), "memory"), "*.md", SearchOption.AllDirectories));

            // Stopping the host wipes the running mount: the Constitution and the agent's memory note exist nowhere on disk in the clear.
            host.Dispose();
            const string note = "Retry a flaky call three times";
            foreach (var file in Directory.EnumerateFiles(dataRoot, "*", SearchOption.AllDirectories))
            {
                var bytes = File.ReadAllBytes(file);
                Assert.DoesNotContain(note, System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
                Assert.DoesNotContain("# Vault", System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
            }

            Assert.False(Directory.Exists(SealedVaultTestRig.VaultPath(dataRoot)));
            Assert.NotEmpty(Directory.EnumerateFiles(dataRoot, "*.bzs", SearchOption.AllDirectories));
        }
        finally
        {
            Environment.SetEnvironmentVariable(_dbEnv, null);
            Environment.SetEnvironmentVariable(_tokenEnv, null);
            Environment.SetEnvironmentVariable("BAZAAR_HOST_DEFVAULT_TEST_KEK", null);
            try { Directory.Delete(dataRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
