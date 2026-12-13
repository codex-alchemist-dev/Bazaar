using System.Text.Json;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Constellation.MemoryTools;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Testing.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// Regression for the company/project memory_store data loss (docs/design/08-memory-system.md section 2 and 6.3), in the real host composition:
/// a company write is staged as a candidate and committed, a project write by a non-member is refused with a truthful result and queues nothing,
/// the agent's later private write still lands, and a row the Vault can never commit (left by the old tool) is quarantined at start, kept and visible.
/// </summary>
public sealed class ConstellationMemoryPoisonedSpoolEndToEndTests
{
    private const string _dbEnv = "BAZAAR_HOST_MEMPOISON_TEST_DB";
    private const string _tokenEnv = "BAZAAR_HOST_MEMPOISON_TEST_TOKEN";
    private static readonly Guid _agent = Guid.Parse("00000000-0000-0000-0000-00000000c0df");
    private static readonly Guid _vaultId = Guid.Parse("00000000-0000-0000-0000-0000000000f2");

    private static async Task<long> CountAsync(NpgsqlDataSource ds, string sql, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand(sql);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static async Task<(ToolDispatchOutcome Outcome, bool Ok, string Json)> StoreAsync(IServiceProvider sp, object args, CancellationToken ct)
    {
        var result = await sp.GetRequiredService<IToolDispatcher>().InvokeAsync(
            new ToolDispatchRequest(_agent, Guid.NewGuid(), Guid.NewGuid(), Bazaar.Server.Agents.TurnRole.Actor, new ModelToolCall("c1", MemoryToolNames.Store, JsonSerializer.Serialize(args)), Idempotent: false), ct);
        var ok = false;
        if (result.ResultJson is { } json)
        {
            using var doc = JsonDocument.Parse(json);
            ok = doc.RootElement.TryGetProperty("ok", out var p) && p.GetBoolean();
        }

        return (result.Outcome, ok, result.ResultJson ?? string.Empty);
    }

    [Fact]
    public async Task A_company_or_project_store_never_poisons_the_spool_and_a_legacy_poisoned_row_is_quarantined()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("hostmempoison", (_, _) => Task.CompletedTask, ct);
        var dataRoot = Path.Combine(Path.GetTempPath(), "bazaar-host-mempoison-" + Guid.NewGuid().ToString("N"));
        var vaultPath = SealedVaultTestRig.VaultPath(dataRoot);
        Environment.SetEnvironmentVariable(_dbEnv, db.ConnectionString);
        Environment.SetEnvironmentVariable(_tokenEnv, "dev-secret-for-memory-poison-test");
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
                ["Bazaar:Host:DataRoot"] = dataRoot,
                ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + _dbEnv,
                ["Bazaar:DevAuth:Enabled"] = "true",
                ["Bazaar:DevAuth:TokenSecret"] = "env:" + _tokenEnv,
                ["Memory:Vault:RepoPath"] = vaultPath,
                ["Memory:Vault:WriterName"] = "Writer",
                ["Memory:Vault:WriterEmail"] = "writer@example.invalid",
                ["Memory:Vault:AuthorEmailFormat"] = "{agent}@agents.example.invalid",
                ["Memory:Vault:VaultId"] = _vaultId.ToString(),
                ["Constellation:VaultId"] = _vaultId.ToString(),
                ["Memory:Batch:IdleSeconds"] = "3600",
                ["Memory:Batch:TickSeconds"] = "3600",
            }.WithMount(dataRoot)).Build();
            var output = new StringWriter();
            Assert.True(0 == await MigrateSubcommand.RunAsync([], output, configuration, ct), output.ToString());

            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
            builder.Configuration.AddConfiguration(configuration);
            builder.Services.AddBazaarHostApplication(builder.Configuration);
            using var host = builder.Build();
            var sp = host.Services;
            await SealedVaultTestRig.SeedAsync(sp, vaultPath, ct);

            // A row the old tool would have spooled: a company note straight into company/memory/. Nothing could ever commit it.
            var spool = sp.GetRequiredService<IMemorySpool>();
            var legacy = new MemoryWriteItem(Guid.NewGuid(), "company/memory/lessons/old-poison-abcdefgh.md", "legacy", null, null, "passed");
            await spool.AppendAsync(legacy, ct);
            var replay = sp.GetServices<IHostedService>().OfType<MemorySpoolReplay>().Single();
            Assert.Equal(0, await replay.ReplayAsync(ct));
            Assert.Equal(1L, await CountAsync(db.DataSource, "SELECT count(*) FROM constellation_memory_spool WHERE quarantined_at IS NOT NULL AND quarantine_reason IS NOT NULL", ct));
            Assert.Single(await spool.ReadQuarantinedAsync(ct));
            Assert.Empty(await spool.ReadAllAsync(ct));

            // A company store is accepted as a proposal in company/candidates/, truthfully.
            var company = await StoreAsync(sp, new { scope = "company", kind = "procedural", title = "Pin ports", body = "Pin the lab ports." }, ct);
            Assert.True(company.Ok, company.Json);
            Assert.Contains("company/candidates/", company.Json, StringComparison.Ordinal);

            // A project store by an agent that is not a member is refused, and says so; nothing is queued for it.
            var project = await StoreAsync(sp, new { scope = "project", project = "lab", kind = "procedural", title = "Lab decision", body = "Nightly soak." }, ct);
            Assert.False(project.Ok, project.Json);
            Assert.Equal(1L, await CountAsync(db.DataSource, "SELECT count(*) FROM constellation_memory_spool WHERE quarantined_at IS NULL", ct));

            // A private store and a private edit after them still land: one turn end commits the company candidate and the private note.
            var priv = await StoreAsync(sp, new { scope = "private", kind = "procedural", title = "Garnet port", body = "Garnet listens on 6380." }, ct);
            Assert.True(priv.Ok, priv.Json);
            var sink = sp.GetRequiredService<Bazaar.Server.Presence.Sources.Abstractions.ITurnActivitySink>();
            await sink.OnTurnActivityAsync(new Bazaar.Server.Presence.Sources.Abstractions.TurnActivity(
                _agent, DateTimeOffset.UtcNow, Bazaar.Server.Presence.Sources.Abstractions.TurnActivityKind.TurnEnded, Guid.NewGuid()), ct);

            Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM constellation_memory_spool WHERE quarantined_at IS NULL", ct));
            var privateNotes = Directory.GetFiles(Path.Combine(vaultPath, "agents", _agent.ToString("D"), "memory"), "*.md", SearchOption.AllDirectories);
            Assert.Contains(privateNotes, f => File.ReadAllText(f).Contains("Garnet listens on 6380", StringComparison.Ordinal));
            var candidates = Directory.GetFiles(Path.Combine(vaultPath, "company", "candidates"), "*.md");
            Assert.Single(candidates);
            Assert.Contains("Pin the lab ports", await File.ReadAllTextAsync(candidates[0], ct), StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(vaultPath, "company", "memory")), "A company store must never land in company/memory/.");

            // The quarantined row is still there, kept and visible.
            Assert.Equal(1L, await CountAsync(db.DataSource, "SELECT count(*) FROM constellation_memory_spool WHERE quarantined_at IS NOT NULL", ct));
        }
        finally
        {
            Environment.SetEnvironmentVariable(_dbEnv, null);
            Environment.SetEnvironmentVariable(_tokenEnv, null);
            try { Directory.Delete(dataRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
