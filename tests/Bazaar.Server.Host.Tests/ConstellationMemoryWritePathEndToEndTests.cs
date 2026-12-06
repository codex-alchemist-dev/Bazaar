using System.Text.Json;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Constellation.MemoryTools;
using Bazaar.Server.Constellation.Tiles;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Testing.Postgres;
using LibGit2Sharp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The Constellation write path in the real host composition (docs/design/08-memory-system.md section 2, docs/design/19-constellation-and-git-solar-system.md
/// "Agent memory governance"): every embedded migration runs in the host's order, then an agent's <c>memory_store</c> call goes through the host's own
/// tool dispatcher (policy included), the host's batch flusher commits it to a real Vault git repository, the graph sink projects it into the
/// <c>constellation_memory_*</c> tables, and the graph the Constellation tile endpoint serves holds the note. Nothing is faked.
/// </summary>
public sealed class ConstellationMemoryWritePathEndToEndTests
{
    private const string _dbEnv = "BAZAAR_HOST_MEMWRITE_TEST_DB";
    private const string _tokenEnv = "BAZAAR_HOST_MEMWRITE_TEST_TOKEN";
    private static readonly Guid _agent = Guid.Parse("00000000-0000-0000-0000-00000000c0de");
    private static readonly Guid _vaultId = Guid.Parse("00000000-0000-0000-0000-0000000000f1");

    private static async Task<long> CountAsync(NpgsqlDataSource ds, string sql, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand(sql);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static void InitVaultRepository(string path)
    {
        Directory.CreateDirectory(path);
        using var repo = new Repository(Repository.Init(path));
        repo.Refs.UpdateTarget("HEAD", "refs/heads/main");
        repo.Config.Set("core.autocrlf", "false");
        File.WriteAllText(Path.Combine(path, "Index.md"), "# Vault\n");
        File.WriteAllText(Path.Combine(path, ".gitattributes"), "* text=auto eol=lf\n");
        Commands.Stage(repo, "*");
        var who = new Signature("Writer", "writer@example.invalid", DateTimeOffset.UtcNow);
        repo.Commit("initial", who, who);
    }

    private static Dictionary<string, string?> Config(string dataRoot, string vaultPath) => new()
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
    };

    private static async Task<ToolDispatchResult> StoreAsync(IServiceProvider sp, CancellationToken ct)
    {
        var args = JsonSerializer.Serialize(new { scope = "private", kind = "procedural", title = "Retry with backoff", body = "Retry a flaky call three times." });
        return await sp.GetRequiredService<IToolDispatcher>().InvokeAsync(
            new ToolDispatchRequest(_agent, Guid.NewGuid(), Guid.NewGuid(), Bazaar.Server.Agents.TurnRole.Actor, new ModelToolCall("c1", MemoryToolNames.Store, args), Idempotent: false), ct);
    }

    private static async Task<Microsoft.Extensions.Hosting.IHost> HostAsync(IConfiguration configuration)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Configuration.AddConfiguration(configuration);
        builder.Services.AddBazaarHostApplication(builder.Configuration);
        return await Task.FromResult(builder.Build());
    }

    [Fact]
    public async Task A_turn_end_commits_the_agents_queued_memory_and_a_restart_replays_the_spool()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("hostmemturn", (_, _) => Task.CompletedTask, ct);
        var dataRoot = Path.Combine(Path.GetTempPath(), "bazaar-host-memturn-" + Guid.NewGuid().ToString("N"));
        var vaultPath = Path.Combine(dataRoot, "vault");
        InitVaultRepository(vaultPath);
        Environment.SetEnvironmentVariable(_dbEnv, db.ConnectionString);
        Environment.SetEnvironmentVariable(_tokenEnv, "dev-secret-for-memory-turn-test");
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(Config(dataRoot, vaultPath)).Build();
            var output = new StringWriter();
            Assert.True(0 == await MigrateSubcommand.RunAsync([], output, configuration, ct), output.ToString());

            // Host one accepts a write (spooled, queued) and "crashes" before any flush: the idle window is an hour.
            using (var first = await HostAsync(configuration))
            {
                Assert.Equal(ToolDispatchOutcome.Executed, (await StoreAsync(first.Services, ct)).Outcome);
                Assert.Equal(1L, await CountAsync(db.DataSource, "SELECT count(*) FROM constellation_memory_spool", ct));
                // The spooled content is sealed at rest (doc 63 section 9, class A): the plain column is empty and the ciphertext is present.
                Assert.Equal(1L, await CountAsync(db.DataSource, "SELECT count(*) FROM constellation_memory_spool WHERE content IS NULL AND content_ct IS NOT NULL AND content_nonce IS NOT NULL", ct));
                Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM constellation_memory_revision", ct));
            }

            // Host two replays the spool at start; the agent's turn end then commits it with no timer involved.
            using var second = await HostAsync(configuration);
            var replay = second.Services.GetServices<IHostedService>().OfType<MemorySpoolReplay>().Single();
            Assert.Equal(1, await replay.ReplayAsync(ct));
            var sink = second.Services.GetRequiredService<Bazaar.Server.Presence.Sources.Abstractions.ITurnActivitySink>();
            await sink.OnTurnActivityAsync(new Bazaar.Server.Presence.Sources.Abstractions.TurnActivity(
                _agent, DateTimeOffset.UtcNow, Bazaar.Server.Presence.Sources.Abstractions.TurnActivityKind.TurnEnded, Guid.NewGuid()), ct);

            Assert.Equal(1L, await CountAsync(db.DataSource, "SELECT count(*) FROM constellation_memory_revision WHERE is_active", ct));
            Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM constellation_memory_spool", ct));
        }
        finally
        {
            Environment.SetEnvironmentVariable(_dbEnv, null);
            Environment.SetEnvironmentVariable(_tokenEnv, null);
            try { Directory.Delete(dataRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task An_agent_memory_store_call_reaches_the_vault_the_memory_graph_and_the_constellation_graph()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("hostmemwrite", (_, _) => Task.CompletedTask, ct);
        var dataRoot = Path.Combine(Path.GetTempPath(), "bazaar-host-memwrite-" + Guid.NewGuid().ToString("N"));
        var vaultPath = Path.Combine(dataRoot, "vault");
        InitVaultRepository(vaultPath);
        Environment.SetEnvironmentVariable(_dbEnv, db.ConnectionString);
        Environment.SetEnvironmentVariable(_tokenEnv, "dev-secret-for-memory-write-test");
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
                ["Memory:Batch:IdleSeconds"] = "1",
                ["Memory:Batch:TickSeconds"] = "1",
            }).Build();

            var output = new StringWriter();
            Assert.True(0 == await MigrateSubcommand.RunAsync([], output, configuration, ct), output.ToString());

            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
            builder.Configuration.AddConfiguration(configuration);
            builder.Services.AddBazaarHostApplication(builder.Configuration);
            using var host = builder.Build();
            var sp = host.Services;

            var graph = sp.GetRequiredService<Bazaar.Server.Constellation.Tiles.IConstellationGraphSource>();
            var before = await graph.GetSnapshotAsync(ct);
            Assert.Empty(before.Nodes);

            // The agent's tool call, through the host's dispatcher: the capability policy entry must exist or the call is denied.
            var dispatcher = sp.GetRequiredService<IToolDispatcher>();
            var args = JsonSerializer.Serialize(new { scope = "private", kind = "procedural", title = "Retry with backoff", body = "Retry a flaky call three times, waiting longer each time." });
            var result = await dispatcher.InvokeAsync(
                new ToolDispatchRequest(_agent, Guid.NewGuid(), Guid.NewGuid(), Bazaar.Server.Agents.TurnRole.Actor, new ModelToolCall("c1", MemoryToolNames.Store, args), Idempotent: false), ct);
            Assert.Equal(ToolDispatchOutcome.Executed, result.Outcome);
            using (var reply = JsonDocument.Parse(result.ResultJson!))
            {
                Assert.True(reply.RootElement.GetProperty("ok").GetBoolean(), result.ResultJson);
            }

            // The host's own idle flusher commits the queued write; run only that service, as the GitHub wake test runs only its processor.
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

            var notes = Directory.GetFiles(Path.Combine(vaultPath, "agents", _agent.ToString("D"), "memory"), "*.md", SearchOption.AllDirectories);
            Assert.Single(notes);
            Assert.Contains("Retry with backoff", await File.ReadAllTextAsync(notes[0], ct), StringComparison.Ordinal);

            // The graph the Constellation tile endpoint serves now holds the note, and the endpoint answers for it.
            var after = await graph.GetSnapshotAsync(ct);
            var docs = await CountAsync(db.DataSource, "SELECT count(*) FROM vault_docs", ct);
            var revs = await CountAsync(db.DataSource, "SELECT count(*) FROM constellation_memory_revision", ct);
            Assert.True(after.Nodes.Count > 0, $"graph nodes 0; vault_docs={docs}; revisions={revs}; state={await CountAsync(db.DataSource, "SELECT count(*) FROM vault_state", ct)}; note={File.ReadAllText(notes[0])}");
            var handler = sp.GetRequiredService<IConstellationTileHandler>();
            var request = new Bazaar.Contracts.Graph.ViewportRequest("e2e", after.GraphVersion, Bazaar.Contracts.Graph.ZoomTier.Near, -1e6f, -1e6f, -1e6f, 1e6f, 1e6f, 1e6f, 100);
            var tile = await handler.HandleAsync(request, ct);
            Assert.Equal(200, tile.StatusCode);

            // The graph read route the pane loads from serves the same graph and the same version as the tile for the owner.
            var read = await sp.GetRequiredService<IConstellationGraphReadHandler>().ReadAsync(Bazaar.Server.Constellation.Tiles.GraphViewer.Owner, ct);
            Assert.Equal(after.GraphVersion, read.GraphVersion);
            Assert.Equal(after.Nodes.Count, read.Nodes.Count);
        }
        finally
        {
            Environment.SetEnvironmentVariable(_dbEnv, null);
            Environment.SetEnvironmentVariable(_tokenEnv, null);
            try { Directory.Delete(dataRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
