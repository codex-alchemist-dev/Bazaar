using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Constellation.MemoryLoop;
using Bazaar.Server.Gateway;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.WorkLife;
using Bazaar.Server.WorkLife.Handover;
using Bazaar.Testing.Postgres;
using LibGit2Sharp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The memory loop in the real host composition (docs/design/08-memory-system.md section 7.1): an agent's turn ends and its episode note is committed to a
/// real Vault repository, the agent's rest (a finished drain) runs consolidation through a fake model that returns a valid reply, the maintenance
/// report appears as a message in the agent's home GC, and the next shift's first turn gets the note in its Memory context section. Real Postgres,
/// real git, the host's own sinks, lock, cursor, GC writer and context sources. Only the model is faked.
/// </summary>
public sealed class MemoryLoopEndToEndTests
{
    private const string _dbEnv = "BAZAAR_HOST_MEMLOOP_TEST_DB";
    private const string _tokenEnv = "BAZAAR_HOST_MEMLOOP_TEST_TOKEN";
    private static readonly Guid _vaultId = Guid.Parse("00000000-0000-0000-0000-0000000000f2");
    private static readonly Guid _workGc = Guid.Parse("00000000-0000-0000-0000-0000000000b7");

    private const string _reply =
        "{\"operations\":[{\"op\":\"create_semantic\",\"slug\":\"shift-report-habit\",\"title\":\"Shift report habit\","
        + "\"body\":\"Moving the card to Review before rest keeps the handover accurate.\"}],"
        + "\"maintenance_report\":\"Folded one finished card into a habit note.\"}";

    private sealed class FakeGateway : IModelGateway
    {
        public int Calls { get; private set; }

        public Task<EmbeddingResult> EmbedAsync(EmbeddingRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public async IAsyncEnumerable<ModelEvent> CallAsync(ModelRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal("consolidation", request.Route);
            Assert.Empty(request.Tools);
            yield return new ModelEvent.TextDelta(_reply);
            yield return new ModelEvent.UsageReported(new GatewayTokenUsage(400, 0, 0, 0, 80, 0));
            yield return new ModelEvent.Done(StopReason.EndTurn, "fake-model");
            await Task.CompletedTask;
        }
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

    private static Dictionary<string, string?> Config(string dataRoot, string vaultPath, bool consolidation) => new()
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
        ["Bazaar:MemoryLoop:Consolidation:Enabled"] = consolidation ? "true" : "false",
    };

    private static IHost Build(IConfiguration configuration, FakeGateway gateway)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Configuration.AddConfiguration(configuration);
        builder.Services.AddBazaarHostApplication(builder.Configuration);
        builder.Services.RemoveAll<IModelGateway>();
        builder.Services.AddSingleton<IModelGateway>(gateway);
        return builder.Build();
    }

    private static AvailabilityTransition Transition(AvailabilityMachineState state, string reason) =>
        new(new AvailabilitySnapshot(state, [], 1, reason), true, reason);

    private static async Task<long> CountAsync(NpgsqlDataSource ds, string sql, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand(sql);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static string[] VaultFiles(string vaultPath, Guid agent, string folder)
    {
        var dir = Path.Combine(vaultPath, "agents", agent.ToString("D"), "memory", folder);
        return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.md", SearchOption.AllDirectories) : [];
    }

    [Fact]
    public async Task A_finished_card_leaves_an_episode_rest_consolidates_it_the_report_lands_in_the_home_gc_and_the_next_shift_recalls_the_note()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("hostmemloop", (_, _) => Task.CompletedTask, ct);
        var dataRoot = Path.Combine(Path.GetTempPath(), "bazaar-host-memloop-" + Guid.NewGuid().ToString("N"));
        var vaultPath = Path.Combine(dataRoot, "vault");
        InitVaultRepository(vaultPath);
        Environment.SetEnvironmentVariable(_dbEnv, db.ConnectionString);
        Environment.SetEnvironmentVariable(_tokenEnv, "dev-secret-for-memory-loop-test");
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(Config(dataRoot, vaultPath, consolidation: true)).Build();
            var output = new StringWriter();
            Assert.True(0 == await MigrateSubcommand.RunAsync([], output, configuration, ct), output.ToString());

            var gateway = new FakeGateway();
            using var host = Build(configuration, gateway);
            var sp = host.Services;
            var agent = await sp.GetRequiredService<IAgentStore>().CreateAsync("Charles", null, ct);
            var activity = sp.GetRequiredService<ITurnActivitySink>();
            var transitions = sp.GetRequiredService<IAvailabilityTransitionSink>();

            // 1. The agent finishes a card: one turn, one tool call, then the turn ends. The episode note is committed by the host's own turn-end flush.
            var turn = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            await activity.OnTurnActivityAsync(new TurnActivity(agent, now, TurnActivityKind.TurnStarted, turn, _workGc, TurnGcKind.Other), ct);
            await activity.OnTurnActivityAsync(new TurnActivity(agent, now, TurnActivityKind.ToolStarted, turn, _workGc, TurnGcKind.Other, ToolName: "kanban.move"), ct);
            await activity.OnTurnActivityAsync(new TurnActivity(agent, now, TurnActivityKind.TurnEnded, turn, _workGc, TurnGcKind.Other), ct);

            var episodes = VaultFiles(vaultPath, agent, "episodes").ToList();
            var episodeFile = Assert.Single(episodes);
            var episodeText = await File.ReadAllTextAsync(episodeFile, ct);
            Assert.Contains("kanban.move x1", episodeText, StringComparison.Ordinal);
            Assert.Contains(_workGc.ToString("D"), episodeText, StringComparison.Ordinal);
            Assert.Contains("type: memory-episode", episodeText, StringComparison.Ordinal);
            var episodeId = Path.GetFileNameWithoutExtension(episodeFile);
            Assert.Equal(0, gateway.Calls);
            // The Vault index accepts the note (an invalid front matter would leave it out of the graph).
            Assert.Equal(1L, await CountAsync(db.DataSource, "SELECT count(*) FROM vault_docs WHERE path LIKE 'agents/%/memory/episodes/%'", ct));

            // 2. The agent rests: the drain completes. The host's worker (consolidation is on) runs the pass through the fake model.
            var worker = sp.GetServices<IHostedService>().OfType<MemoryLoopWorker>().Single();
            await worker.StartAsync(ct);
            try
            {
                await transitions.OnTransitionAsync(agent, Transition(AvailabilityMachineState.Off, "drain complete"), now, ct);

                var homeGc = HandoverHomeGc.IdFor(agent);
                var reader = sp.GetRequiredService<IGcAgentContextReader>();
                var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
                IReadOnlyList<Bazaar.Contracts.Wire.WireGcMessage> posts = [];
                while (posts.Count == 0)
                {
                    Assert.True(DateTimeOffset.UtcNow < deadline, "The maintenance report did not reach the home GC in 60 seconds.");
                    await Task.Delay(100, ct);
                    try
                    {
                        posts = await reader.ReadTailAsync(homeGc, 10, ct);
                    }
                    catch (Bazaar.Server.Gc.GcNotFoundException)
                    {
                        // The pass has not made the home GC yet.
                    }
                }

                // 3. The report is a visible message, composed from facts, with the model's text quoted as data.
                var report = Assert.Single(posts);
                Assert.Contains("Memory consolidation: done, notes committed.", report.Text, StringComparison.Ordinal);
                Assert.Contains("Episodes read: 1", report.Text, StringComparison.Ordinal);
                Assert.Contains("1 accepted, 0 rejected", report.Text, StringComparison.Ordinal);
                Assert.Contains("> Folded one finished card into a habit note.", report.Text, StringComparison.Ordinal);
            }
            finally
            {
                await worker.StopAsync(CancellationToken.None);
            }

            Assert.Equal(1, gateway.Calls);
            var semantic = Assert.Single(VaultFiles(vaultPath, agent, "semantic"));
            var semanticText = await File.ReadAllTextAsync(semantic, ct);
            Assert.Contains("Shift report habit", semanticText, StringComparison.Ordinal);
            Assert.Contains(episodeId, semanticText, StringComparison.Ordinal);
            Assert.Equal(episodeId, await new Bazaar.Server.Constellation.Memory.PgConsolidationCursor(db.DataSource).GetAsync(agent.ToString("D"), ct));

            // 4. The next shift starts: its first turn gets the recent notes in the Memory section, with no trigger text to match against.
            await transitions.OnTransitionAsync(agent, Transition(AvailabilityMachineState.OnShift, "ScheduleStart: on shift"), now.AddHours(8), ct);
            var recall = sp.GetServices<IContextSource>().OfType<ShiftRecallSource>().Single();
            var request = new TurnContextRequest(agent, Guid.NewGuid(), TurnRole.Actor, "schedule", []);
            // The first turn since the server started was already armed by the host's start state; the shift start armed it again.
            var first = await recall.ReadAsync(request, ct);
            Assert.All(first, i => Assert.Equal(ContextSection.Memory, i.Section));
            Assert.Contains(first, i => i.Text.Contains("Shift report habit", StringComparison.Ordinal));
            Assert.Contains(first, i => i.Text.Contains("kanban.move x1", StringComparison.Ordinal));
            Assert.Empty(await recall.ReadAsync(request, ct));
        }
        finally
        {
            Environment.SetEnvironmentVariable(_dbEnv, null);
            Environment.SetEnvironmentVariable(_tokenEnv, null);
            try { Directory.Delete(dataRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task With_consolidation_left_off_the_episode_is_still_written_no_pass_runs_and_the_next_shift_still_recalls()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("hostmemloopoff", (_, _) => Task.CompletedTask, ct);
        var dataRoot = Path.Combine(Path.GetTempPath(), "bazaar-host-memloopoff-" + Guid.NewGuid().ToString("N"));
        var vaultPath = Path.Combine(dataRoot, "vault");
        InitVaultRepository(vaultPath);
        Environment.SetEnvironmentVariable(_dbEnv, db.ConnectionString);
        Environment.SetEnvironmentVariable(_tokenEnv, "dev-secret-for-memory-loop-off-test");
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(Config(dataRoot, vaultPath, consolidation: false)).Build();
            var output = new StringWriter();
            Assert.True(0 == await MigrateSubcommand.RunAsync([], output, configuration, ct), output.ToString());

            var gateway = new FakeGateway();
            using var host = Build(configuration, gateway);
            var sp = host.Services;
            var agent = await sp.GetRequiredService<IAgentStore>().CreateAsync("Mina", null, ct);
            var turn = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var activity = sp.GetRequiredService<ITurnActivitySink>();
            await activity.OnTurnActivityAsync(new TurnActivity(agent, now, TurnActivityKind.ToolStarted, turn, _workGc, TurnGcKind.Other, ToolName: "git.push"), ct);
            await activity.OnTurnActivityAsync(new TurnActivity(agent, now, TurnActivityKind.TurnEnded, turn, _workGc, TurnGcKind.Other), ct);
            await sp.GetRequiredService<IAvailabilityTransitionSink>().OnTransitionAsync(agent, Transition(AvailabilityMachineState.Off, "drain complete"), now, ct);

            Assert.Empty(sp.GetServices<IHostedService>().OfType<MemoryLoopWorker>());
            Assert.Single(VaultFiles(vaultPath, agent, "episodes"));
            Assert.Empty(VaultFiles(vaultPath, agent, "semantic"));
            Assert.Equal(0, gateway.Calls);
            Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM constellation_memory_consolidation_cursor", ct));

            var recall = sp.GetServices<IContextSource>().OfType<ShiftRecallSource>().Single();
            var items = await recall.ReadAsync(new TurnContextRequest(agent, Guid.NewGuid(), TurnRole.Actor, "schedule", []), ct);
            Assert.Contains(items, i => i.Text.Contains("git.push x1", StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable(_dbEnv, null);
            Environment.SetEnvironmentVariable(_tokenEnv, null);
            try { Directory.Delete(dataRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
