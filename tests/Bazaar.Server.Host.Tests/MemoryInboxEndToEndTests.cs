using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Constellation.Memory.Notes;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Trust;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Constellation.MemoryInbox;
using Bazaar.Server.Constellation.MemoryLoop;
using Bazaar.Server.Gateway;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.Security.Taint;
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
/// The memory inbox, the dreaming pass and the owner's erase in the real host composition (docs/design/08-memory-system.md sections 7.4 to 7.6). An agent's
/// rest runs the dreaming pass through a fake model; the proposals are held in the real inbox table, nothing is written to the Vault, and the arrival is a
/// message in the agent's home GC. The owner promotes one candidate (a commit in the real git Vault, and a message), then orders the agent's memory erased
/// (tombstones in the Vault, held items removed, and a message). Real Postgres, real git, the host's own poster, GC and worker. Only the model is faked.
/// </summary>
public sealed class MemoryInboxEndToEndTests
{
    private const string _dbEnv = "BAZAAR_HOST_MEMINBOX_TEST_DB";
    private const string _tokenEnv = "BAZAAR_HOST_MEMINBOX_TEST_TOKEN";
    private static readonly Guid _vaultId = Guid.Parse("00000000-0000-0000-0000-0000000000f3");
    private const string _noteId = "01JAAAAAAAAAAAAAAAAAAAAAA1";

    private sealed class FakeGateway : IModelGateway
    {
        public string Reply { get; set; } = "{}";

        public int Calls { get; private set; }

        public Task<EmbeddingResult> EmbedAsync(EmbeddingRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public async IAsyncEnumerable<ModelEvent> CallAsync(ModelRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal("dreaming", request.Route);
            Assert.Empty(request.Tools);
            yield return new ModelEvent.TextDelta(Reply);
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
        ["Bazaar:MemoryLoop:Consolidation:Enabled"] = "false",
        ["Bazaar:MemoryLoop:Dreaming:Enabled"] = "true",
    };

    private static AvailabilityTransition Transition(AvailabilityMachineState state, string reason) =>
        new(new AvailabilitySnapshot(state, [], 1, reason), true, reason);

    private static async Task<long> CountAsync(NpgsqlDataSource ds, string sql, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand(sql);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static async Task<IReadOnlyList<Bazaar.Contracts.Wire.WireGcMessage>> WaitForPostsAsync(IServiceProvider sp, Guid agent, int count, CancellationToken ct)
    {
        var reader = sp.GetRequiredService<IGcAgentContextReader>();
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (true)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, $"The home GC did not reach {count} message(s) in 60 seconds.");
            try
            {
                var posts = await reader.ReadTailAsync(HandoverHomeGc.IdFor(agent), 50, ct);
                if (posts.Count >= count)
                {
                    return posts;
                }
            }
            catch (Bazaar.Server.Gc.GcNotFoundException)
            {
                // The home GC is not made yet.
            }

            await Task.Delay(100, ct);
        }
    }

    private static string NoteText(string id, string title, string body)
    {
        var note = new MemoryNote(id, MemoryNoteTypes.TypeFor(MemoryKind.Semantic), title, null, MemoryKind.Semantic, MemoryNoteStatus.Active, 1,
            MemoryTier.AgentVerified, ContentTrust.Agent, false, null, [], [], null, []);
        return NoteDocument.Create(note, body).Serialize();
    }

    [Fact]
    public async Task Dreaming_holds_candidates_in_the_inbox_the_owner_promotes_one_and_erases_the_rest_and_each_step_is_a_home_gc_message()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("hostmeminbox", (_, _) => Task.CompletedTask, ct);
        var dataRoot = Path.Combine(Path.GetTempPath(), "bazaar-host-meminbox-" + Guid.NewGuid().ToString("N"));
        var vaultPath = Path.Combine(dataRoot, "vault");
        InitVaultRepository(vaultPath);
        Environment.SetEnvironmentVariable(_dbEnv, db.ConnectionString);
        Environment.SetEnvironmentVariable(_tokenEnv, "dev-secret-for-memory-inbox-test");
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(Config(dataRoot, vaultPath)).Build();
            var output = new StringWriter();
            Assert.True(0 == await MigrateSubcommand.RunAsync([], output, configuration, ct), output.ToString());

            var gateway = new FakeGateway();
            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
            builder.Configuration.AddConfiguration(configuration);
            builder.Services.AddBazaarHostApplication(builder.Configuration);
            builder.Services.RemoveAll<IModelGateway>();
            builder.Services.AddSingleton<IModelGateway>(gateway);
            using var host = builder.Build();
            var sp = host.Services;
            var agent = await sp.GetRequiredService<IAgentStore>().CreateAsync("Charles", null, ct);
            var agentText = agent.ToString("D");
            var vault = sp.GetRequiredService<IMemoryVault>();

            // The agent holds two notes of its own: one is worth tightening, one is the duplicate of it.
            var keepPath = $"agents/{agentText}/memory/semantic/standup-habit.md";
            var seeded = NoteText(_noteId, "Standup habit", "Post the standup note before 9.");
            var seed = await vault.CommitAsync(MemoryBatch.Create(agentText,
                [new MemoryWriteItem(Guid.NewGuid(), keepPath, seeded, null, null, "seed")]), ct);
            Assert.True(seed.Succeeded, seed.FailureReason);
            gateway.Reply = "{\"proposals\":["
                + $"{{\"op\":\"rewrite\",\"path\":\"{keepPath}\",\"title\":\"Standup habit\",\"body\":\"Post the standup note in the project GC before 9.\",\"reason\":\"say where\"}},"
                + "{\"op\":\"failure_lesson\",\"slug\":\"missed-standup\",\"title\":\"Missed the standup\",\"body\":\"Set a reminder before rest.\",\"reason\":\"episode\"}],"
                + "\"summary\":\"one correction, one lesson\"}";

            // 1. The agent rests. The dreaming pass runs; nothing is written to the Vault, and two messages say what happened.
            var worker = sp.GetServices<IHostedService>().OfType<MemoryLoopWorker>().Single();
            await worker.StartAsync(ct);
            try
            {
                await sp.GetRequiredService<IAvailabilityTransitionSink>().OnTransitionAsync(agent, Transition(AvailabilityMachineState.Off, "drain complete"), DateTimeOffset.UtcNow, ct);
                var posts = await WaitForPostsAsync(sp, agent, 2, ct);
                Assert.Contains(posts, p => p.Text.Contains("2 candidate(s)", StringComparison.Ordinal) && p.Text.Contains("\"Missed the standup\"", StringComparison.Ordinal));
                Assert.Contains(posts, p => p.Text.Contains("Dreaming pass:", StringComparison.Ordinal) && p.Text.Contains("quoted as data", StringComparison.Ordinal));
            }
            finally
            {
                await worker.StopAsync(CancellationToken.None);
            }

            Assert.Equal(1, gateway.Calls);
            Assert.Equal(seeded, await File.ReadAllTextAsync(Path.Combine(vaultPath, keepPath), ct));
            Assert.Empty(Directory.Exists(Path.Combine(vaultPath, "agents", agentText, "memory", "failures")) ? Directory.GetFiles(Path.Combine(vaultPath, "agents", agentText, "memory", "failures")) : []);
            Assert.Equal(2L, await CountAsync(db.DataSource, "SELECT count(*) FROM constellation_memory_inbox_item WHERE status = 'pending'", ct));

            // 2. The owner promotes the correction to T2: a commit in the Vault, and a message.
            var store = sp.GetRequiredService<IMemoryInboxStore>();
            var inbox = sp.GetRequiredService<InboxService>();
            var patch = (await store.ListAsync(agentText, InboxStatus.Pending, 10, ct)).Single(i => i.Kind == InboxKind.Patch);
            Assert.Equal(InboxDecisionOutcome.Done, await inbox.PromoteAsync(patch.Id, MemoryTier.AgentVerified, Guid.NewGuid().ToString("D"), ct));
            var promoted = await File.ReadAllTextAsync(Path.Combine(vaultPath, keepPath), ct);
            Assert.Contains("Post the standup note in the project GC before 9.", promoted, StringComparison.Ordinal);
            Assert.Equal(1L, await CountAsync(db.DataSource, "SELECT count(*) FROM constellation_memory_inbox_item WHERE status = 'promoted'", ct));
            await WaitForPostsAsync(sp, agent, 3, ct);

            // 3. The owner orders the agent's memory erased: tombstones, the held lesson removed, a message with the residual-risk note.
            var eraser = sp.GetRequiredService<MemoryEraser>();
            var result = await eraser.EraseAsync(new EraseOrder(agent, null, null, true), Guid.NewGuid().ToString("D"), ct);
            Assert.Equal(EraseStatus.Erased, result.Status);
            Assert.True(result.Notes >= 1);
            Assert.Equal(2, result.InboxItems);
            var erased = await File.ReadAllTextAsync(Path.Combine(vaultPath, keepPath), ct);
            Assert.Contains("[erased]", erased, StringComparison.Ordinal);
            foreach (var file in Directory.GetFiles(Path.Combine(vaultPath, "agents", agentText, "memory"), "*.md", SearchOption.AllDirectories))
            {
                Assert.Contains("[erased]", await File.ReadAllTextAsync(file, ct), StringComparison.Ordinal);
            }

            Assert.DoesNotContain("standup note", erased, StringComparison.Ordinal);
            var all = await WaitForPostsAsync(sp, agent, 4, ct);
            Assert.Contains(all, p => p.Text.Contains("Memory erase:", StringComparison.Ordinal) && p.Text.Contains("git history", StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable(_dbEnv, null);
            Environment.SetEnvironmentVariable(_tokenEnv, null);
            try { Directory.Delete(dataRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
