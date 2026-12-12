using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Constellation.Memory.Notes;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Trust;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Vault.Access;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.WorkLife;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Constellation.MemoryInbox.Tests;

/// <summary>
/// The owner's memory review routes (docs/design/08-memory-system.md sections 7.4 and 7.6, PROPOSED) over HTTP: who may call, the status each refusal gets, and what is written.
/// The caller is chosen by the X-Test-Kind header: absent is 401, "owner" or any other kind is a principal of that kind.
/// </summary>
public sealed class InboxRoutesTests
{
    private static readonly Guid _principalId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private const string _id1 = "01JBBBBBBBBBBBBBBBBBBBBBB1";

    private sealed class HeaderAuth : IHttpCallerAuthenticator
    {
        public Task<(PrincipalRef? Principal, IResult? Failure)> AuthenticateAsync(HttpContext http)
        {
            var kind = http.Request.Headers["X-Test-Kind"].ToString();
            return Task.FromResult<(PrincipalRef?, IResult?)>(kind.Length == 0 ? (null, Results.StatusCode(401)) : (new PrincipalRef(_principalId, kind), null));
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        public required FakeStore Store { get; init; }
        public required FakeVault Vault { get; init; }
        public required FakeTimeProvider Time { get; init; }
        public required IHost Host { get; init; }
        public required HttpClient Client { get; init; }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            Host.Dispose();

        }
    }

    private static Rig Build()
    {
        var store = new FakeStore();
        var vault = new FakeVault();
        var poster = new FakeHomePoster();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 3, 0, 0, TimeSpan.Zero));
        var options = new MemoryInboxOptions();
        var inbox = new InboxService(store, vault, poster, null, time);
        var host = new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(s =>
                {
                    s.AddRouting();
                    s.AddSingleton<IHttpCallerAuthenticator>(new HeaderAuth());
                    s.AddSingleton<IMemoryInboxStore>(store);
                    s.AddSingleton<IMemoryVault>(vault);
                    s.AddSingleton<IAgentHomeGcPoster>(poster);
                    s.AddSingleton(inbox);
                    s.AddSingleton(options);
                })
                .Configure(app => app.UseRouting().UseEndpoints(e => e.MapBazaarMemoryInbox(b => b))))
            .Build();
        host.Start();
        return new Rig { Store = store, Vault = vault, Time = time, Host = host, Client = host.GetTestClient() };
    }

    private static InboxItem Pending(Guid id, long? baseVersion = 1, string target = "agents/11111111-1111-1111-1111-111111111111/memory/semantic/tea.md") => new(
        id, Notes.Agent.ToString("D"), InboxOp.Rewrite, InboxKind.Patch, target, baseVersion, Notes.Text(MemoryKind.Semantic, _id1, "Tea", "Better."), "Tea", [], true, "dreamed", "run-1",
        InboxStatus.Pending, null, null, null, new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.Zero));

    private static HttpRequestMessage Req(HttpMethod method, string url, string? kind, string? json = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (kind is not null)
        {
            request.Headers.Add("X-Test-Kind", kind);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return request;
    }

    private static string Url(string suffix = "") => $"/memory/inbox{suffix}";

    [Fact]
    public async Task Every_route_refuses_an_unauthenticated_caller_with_401_and_any_other_principal_with_403()
    {
        await using var rig = Build();
        var id = Guid.NewGuid();
        rig.Store.Items.Add(Pending(id));
        var routes = new (HttpMethod Method, string Url, string? Body)[]
        {
            (HttpMethod.Get, Url(), null),
            (HttpMethod.Get, Url($"/{id:D}"), null),
            (HttpMethod.Post, Url($"/{id:D}/promote"), "{}"),
            (HttpMethod.Post, Url($"/{id:D}/reject"), "{}"),
            (HttpMethod.Post, "/memory/erase", "{}"),
        };

        foreach (var (method, url, body) in routes)
        {
            using var anonymous = await rig.Client.SendAsync(Req(method, url, null, body), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

            foreach (var kind in new[] { "agent", "human" })
            {
                using var refused = await rig.Client.SendAsync(Req(method, url, kind, body), TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            }
        }

        Assert.Equal(InboxStatus.Pending, rig.Store.Items.Single().Status);
    }

    [Fact]
    public async Task The_owner_lists_pending_items_and_may_filter_by_agent_and_status()
    {
        await using var rig = Build();
        rig.Store.Items.Add(Pending(Guid.NewGuid()));
        rig.Store.Items.Add(Pending(Guid.NewGuid()) with { AgentId = Guid.NewGuid().ToString("D") });

        using var all = await rig.Client.SendAsync(Req(HttpMethod.Get, Url(), "owner"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        var listed = await all.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(2, listed.GetProperty("items").GetArrayLength());

        using var byAgent = await rig.Client.SendAsync(Req(HttpMethod.Get, Url($"?agent={Notes.Agent:D}"), "owner"), TestContext.Current.CancellationToken);
        var filtered = await byAgent.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Single(filtered.GetProperty("items").EnumerateArray());

        using var rejectedOnly = await rig.Client.SendAsync(Req(HttpMethod.Get, Url("?status=rejected"), "owner"), TestContext.Current.CancellationToken);
        var none = await rejectedOnly.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Empty(none.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task The_owner_reads_one_item_with_its_proposed_and_current_text_and_an_untrusted_label()
    {
        await using var rig = Build();
        var id = Guid.NewGuid();
        rig.Store.Items.Add(Pending(id));
        rig.Vault.Seed("agents/11111111-1111-1111-1111-111111111111/memory/semantic/tea.md", Notes.Text(MemoryKind.Semantic, _id1, "Tea", "Owner likes tea."));

        using var response = await rig.Client.SendAsync(Req(HttpMethod.Get, Url($"/{id:D}"), "owner"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Contains("Better.", detail.GetProperty("proposedText").GetString());
        Assert.Contains("Owner likes tea.", detail.GetProperty("currentText").GetString());
        Assert.Contains("Nothing here is written until the owner promotes it", detail.GetProperty("label").GetString());
        Assert.Equal("pending", detail.GetProperty("item").GetProperty("status").GetString());
    }

    [Fact]
    public async Task An_unknown_item_is_404_on_show_promote_and_reject()
    {
        await using var rig = Build();
        var missing = Guid.NewGuid();

        using var show = await rig.Client.SendAsync(Req(HttpMethod.Get, Url($"/{missing:D}"), "owner"), TestContext.Current.CancellationToken);
        using var promote = await rig.Client.SendAsync(Req(HttpMethod.Post, Url($"/{missing:D}/promote"), "owner", "{}"), TestContext.Current.CancellationToken);
        using var reject = await rig.Client.SendAsync(Req(HttpMethod.Post, Url($"/{missing:D}/reject"), "owner", "{}"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, show.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, promote.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, reject.StatusCode);
    }

    [Fact]
    public async Task A_promote_with_a_tier_other_than_T2_or_T3_is_400_and_writes_nothing()
    {
        await using var rig = Build();
        var id = Guid.NewGuid();
        rig.Store.Items.Add(Pending(id));

        using var response = await rig.Client.SendAsync(Req(HttpMethod.Post, Url($"/{id:D}/promote"), "owner", """{"tier":"T9"}"""), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(InboxStatus.Pending, rig.Store.Items.Single().Status);
        Assert.Equal(0, rig.Vault.Commits);
    }

    [Fact]
    public async Task A_promote_writes_the_note_once_and_a_second_promote_is_409_not_pending()
    {
        await using var rig = Build();
        var id = Guid.NewGuid();
        rig.Store.Items.Add(Pending(id));
        rig.Vault.Seed("agents/11111111-1111-1111-1111-111111111111/memory/semantic/tea.md", Notes.Text(MemoryKind.Semantic, _id1, "Tea", "Owner likes tea."));

        using var first = await rig.Client.SendAsync(Req(HttpMethod.Post, Url($"/{id:D}/promote"), "owner", """{"tier":"T3"}"""), TestContext.Current.CancellationToken);
        using var second = await rig.Client.SendAsync(Req(HttpMethod.Post, Url($"/{id:D}/promote"), "owner", """{"tier":"T3"}"""), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("done", (await first.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("outcome").GetString());
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("not_pending", (await second.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("error").GetString());
        Assert.Equal(1, rig.Vault.Commits);
    }

    [Fact]
    public async Task A_promote_whose_base_moved_is_409_stale_and_writes_nothing()
    {
        await using var rig = Build();
        var id = Guid.NewGuid();
        rig.Store.Items.Add(Pending(id, baseVersion: 5));
        rig.Vault.Seed("agents/11111111-1111-1111-1111-111111111111/memory/semantic/tea.md", Notes.Text(MemoryKind.Semantic, _id1, "Tea", "Owner likes tea.", version: 1));

        using var response = await rig.Client.SendAsync(Req(HttpMethod.Post, Url($"/{id:D}/promote"), "owner", "{}"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("stale", (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("error").GetString());
        Assert.Equal(0, rig.Vault.Commits);
        Assert.Equal(InboxStatus.Stale, rig.Store.Items.Single().Status);
    }

    [Fact]
    public async Task A_reject_records_the_reason_and_a_second_reject_is_409()
    {
        await using var rig = Build();
        var id = Guid.NewGuid();
        rig.Store.Items.Add(Pending(id));

        using var first = await rig.Client.SendAsync(Req(HttpMethod.Post, Url($"/{id:D}/reject"), "owner", """{"reason":"not true"}"""), TestContext.Current.CancellationToken);
        using var second = await rig.Client.SendAsync(Req(HttpMethod.Post, Url($"/{id:D}/reject"), "owner", """{"reason":"again"}"""), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var stored = rig.Store.Items.Single();
        Assert.Equal(InboxStatus.Rejected, stored.Status);
        Assert.Equal("not true", stored.DecisionNote);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(0, rig.Vault.Commits);
    }
}
