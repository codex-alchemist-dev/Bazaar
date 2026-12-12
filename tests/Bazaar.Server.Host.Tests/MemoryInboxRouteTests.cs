using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Bazaar.Http.RateLimiting;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Constellation.Memory.Retrieval;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.MemoryInbox;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Vault.Access;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.WorkLife;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// HTTP-level coverage of the owner's memory review and erase routes (docs/design/08-memory-system.md sections 7.4 to 7.6, PROPOSED).
/// The routes are the real <see cref="MemoryInboxRoutes"/> over the real <see cref="InboxService"/> and <see cref="MemoryEraser"/> and the real
/// caller authenticator; only the store, vault and home GC are in-process fakes, so the tests show the owner gets through and anyone else is refused
/// before any state changes.
/// </summary>
public sealed class MemoryInboxRouteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly PrincipalRef _owner = new(Guid.NewGuid(), "owner");
    private static readonly PrincipalRef _agent = new(Guid.NewGuid(), "agent");

    private sealed class TokenAuthenticator : IConnectionAuthenticator
    {
        public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken ct) =>
            ValueTask.FromResult(credential?.Value switch
            {
                "owner-token" => AuthResult.Success(_owner),
                "agent-token" => AuthResult.Success(_agent),
                _ => AuthResult.Fail("bad token"),
            });
    }

    private sealed class FakeStore : IMemoryInboxStore
    {
        public ConcurrentDictionary<Guid, InboxItem> Items { get; } = new();

        public Task AddAsync(IReadOnlyList<InboxItem> items, CancellationToken ct)
        {
            foreach (var item in items)
            {
                Items[item.Id] = item;
            }

            return Task.CompletedTask;
        }

        public Task<InboxItem?> GetAsync(Guid id, CancellationToken ct) =>
            Task.FromResult(Items.TryGetValue(id, out var item) ? item : null);

        public Task<IReadOnlyList<InboxItem>> ListAsync(string? agentId, InboxStatus? status, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<InboxItem>>(Items.Values
                .Where(i => agentId is null || i.AgentId == agentId)
                .Where(i => status is null || i.Status == status)
                .OrderByDescending(i => i.CreatedAt)
                .Take(limit)
                .ToList());

        public Task<int> CountPendingAsync(string agentId, CancellationToken ct) =>
            Task.FromResult(Items.Values.Count(i => i.AgentId == agentId && i.Status == InboxStatus.Pending));

        public Task<DateTimeOffset?> NewestAsync(string agentId, CancellationToken ct) =>
            Task.FromResult(Items.Values.Where(i => i.AgentId == agentId).Select(i => (DateTimeOffset?)i.CreatedAt).Max());

        public Task<bool> TryDecideAsync(Guid id, InboxStatus status, string decidedBy, string? note, DateTimeOffset at, CancellationToken ct)
        {
            if (!Items.TryGetValue(id, out var item) || item.Status != InboxStatus.Pending)
            {
                return Task.FromResult(false);
            }

            Items[id] = item with { Status = status, DecidedBy = decidedBy, DecidedAt = at, DecisionNote = note };
            return Task.FromResult(true);
        }

        public Task<int> ExpireAsync(DateTimeOffset olderThan, DateTimeOffset at, CancellationToken ct) => Task.FromResult(0);

        public Task<int> DeleteForAgentAsync(string agentId, IReadOnlyCollection<string>? paths, CancellationToken ct)
        {
            var doomed = Items.Values.Where(i => i.AgentId == agentId && (paths is null || paths.Contains(i.TargetPath))).Select(i => i.Id).ToList();
            foreach (var id in doomed)
            {
                Items.TryRemove(id, out _);
            }

            return Task.FromResult(doomed.Count);
        }
    }

    private sealed class FakeVault : IMemoryVault
    {
        public Task<MemoryCommitResult> CommitAsync(MemoryBatch batch, CancellationToken ct) =>
            Task.FromResult(MemoryCommitResult.Success("sha-test"));

        public Task<string?> ReadNoteAsync(VaultPath path, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<IReadOnlyList<VaultPath>> ListAsync(string areaPrefix, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<VaultPath>>([]);

        public Task<IReadOnlyList<RankedHit>> SearchLexicalAsync(string queryText, string areaPrefix, int maxCandidates, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<RankedHit>>([]);

        public Task<VaultPath?> FindNoteByIdAsync(string noteId, CancellationToken ct) => Task.FromResult<VaultPath?>(null);
    }

    private sealed class FakeHomeGc : IAgentHomeGcPoster
    {
        public Task<HomeGcPostOutcome> PostAsync(Guid agentId, string clientMessageId, string text, CancellationToken ct) =>
            Task.FromResult(HomeGcPostOutcome.Posted);
    }

    private sealed record Started(WebApplication App, HttpClient Client, FakeStore Store);

    private static async Task<Started> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var store = new FakeStore();
        var vault = new FakeVault();
        var poster = new FakeHomeGc();
        builder.Services.AddSingleton<IMemoryInboxStore>(store);
        builder.Services.AddSingleton<IMemoryVault>(vault);
        builder.Services.AddSingleton(new InboxService(store, vault, poster, null, TimeProvider.System));
        builder.Services.AddSingleton(new MemoryEraser(vault, store, poster, null, null, new MemoryInboxOptions(), TimeProvider.System));
        builder.Services.AddSingleton<IConnectionAuthenticator, TokenAuthenticator>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IHttpCallerAuthenticator, HttpCallerAuthenticator>();
        builder.Services.AddSingleton(Options.Create(new WireOptions()));
        builder.Services.AddSingleton<IHttpRateLimiter>(new HttpRateLimiter(new HttpRateLimitOptions(), TimeProvider.System));
        var app = builder.Build();
        app.MapBazaarMemoryInbox(route => route);
        await app.StartAsync(Ct);
        return new Started(app, app.GetTestClient(), store);
    }

    private static InboxItem Pending(string agentId, string path = "agents/x/memory/semantic/a.md") => new(
        Guid.NewGuid(), agentId, InboxOp.Rewrite, InboxKind.Patch, path, 1, "held note text", "Held candidate", [], false,
        "dreaming", "run-1", InboxStatus.Pending, null, null, null, DateTimeOffset.UtcNow);

    private static void Bearer(HttpClient client, string token) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    [Fact]
    public async Task An_agent_is_refused_with_403_on_every_owner_inbox_and_erase_route_and_nothing_changes()
    {
        var started = await StartAsync();
        await using (started.App)
        {
            var agent = Guid.NewGuid();
            var item = Pending(agent.ToString("D"));
            started.Store.Items[item.Id] = item;
            var client = started.Client;
            Bearer(client, "agent-token");

            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/memory/inbox", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/memory/inbox/{item.Id}", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/memory/inbox/{item.Id}/promote", Json("{\"tier\":\"T2\"}"), Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/memory/inbox/{item.Id}/reject", Json("{\"reason\":\"no\"}"), Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/memory/erase", Json($"{{\"agentId\":\"{agent:D}\",\"all\":true}}"), Ct)).StatusCode);

            // Refused before any state change: the candidate is still pending and the agent's items are still there.
            Assert.Equal(InboxStatus.Pending, started.Store.Items[item.Id].Status);
            Assert.Single(started.Store.Items);
        }
    }

    [Fact]
    public async Task No_token_or_a_bad_token_is_401_on_the_owner_routes()
    {
        var started = await StartAsync();
        await using (started.App)
        {
            var client = started.Client;

            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/memory/inbox", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/memory/erase", Json("{\"all\":true}"), Ct)).StatusCode);
            Bearer(client, "wrong");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/memory/inbox", Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task The_owner_lists_and_shows_a_held_candidate()
    {
        var started = await StartAsync();
        await using (started.App)
        {
            var item = Pending(Guid.NewGuid().ToString("D"));
            started.Store.Items[item.Id] = item;
            Bearer(started.Client, "owner-token");

            var list = await started.Client.GetAsync("/memory/inbox?status=pending", Ct);
            var show = await started.Client.GetAsync($"/memory/inbox/{item.Id}", Ct);

            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            Assert.Contains("Held candidate", await list.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.OK, show.StatusCode);
            Assert.Contains("held note text", await show.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_owner_rejects_a_candidate_through_the_route()
    {
        var started = await StartAsync();
        await using (started.App)
        {
            var item = Pending(Guid.NewGuid().ToString("D"));
            started.Store.Items[item.Id] = item;
            Bearer(started.Client, "owner-token");

            var reject = await started.Client.PostAsync($"/memory/inbox/{item.Id}/reject", Json("{\"reason\":\"not useful\"}"), Ct);

            Assert.Equal(HttpStatusCode.OK, reject.StatusCode);
            Assert.Equal(InboxStatus.Rejected, started.Store.Items[item.Id].Status);
            Assert.Equal("owner:" + _owner.Id.ToString("D"), started.Store.Items[item.Id].DecidedBy);
        }
    }

    [Fact]
    public async Task The_owner_erases_an_agents_memory_through_the_route_and_a_bad_order_is_400()
    {
        var started = await StartAsync();
        await using (started.App)
        {
            var agent = Guid.NewGuid();
            var item = Pending(agent.ToString("D"));
            started.Store.Items[item.Id] = item;
            Bearer(started.Client, "owner-token");

            var missingAgent = await started.Client.PostAsync("/memory/erase", Json("{\"all\":true}"), Ct);
            var erase = await started.Client.PostAsync("/memory/erase", Json($"{{\"agentId\":\"{agent:D}\",\"all\":true}}"), Ct);

            Assert.Equal(HttpStatusCode.BadRequest, missingAgent.StatusCode);
            Assert.Equal(HttpStatusCode.OK, erase.StatusCode);
            Assert.Contains("\"erased\"", await erase.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            Assert.DoesNotContain(item.Id, started.Store.Items.Keys);
        }
    }
}
