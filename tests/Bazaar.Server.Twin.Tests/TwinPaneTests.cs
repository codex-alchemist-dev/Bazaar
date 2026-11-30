using System.Net;
using System.Text.Json;
using Bazaar.Client.Twin.Panes;
using Bazaar.Server.Memory.Access;
using Bazaar.Server.Twin.Prose;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Twin.Tests;

public sealed class TwinPaneTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 4, 0, 0, TimeSpan.Zero);
    private static readonly Guid _agentId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static TwinFactEntry Fact(string project, string subject, TwinTrust trust = TwinTrust.AgentVerified, string? commit = "abc123") =>
        new(project, "dependency", subject, "10.0.1", 0.95, TwinFactState.Active, trust, "repo-file",
            [new TwinSourceRef("repo-file", "Directory.Packages.props", commit)], null, _now);

    private sealed class FixedPages(params TwinPageView[] pages) : ITwinPageReader
    {
        public Task<IReadOnlyList<TwinPageView>> ReadPagesAsync(string projectId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TwinPageView>>(projectId == "alpha" ? pages : []);
    }

    private static async Task<(InMemoryTwinFactStore Store, TwinPaneService Pane)> SeedAsync(IProjectMembership? membership)
    {
        var store = new InMemoryTwinFactStore();
        await store.UpsertAsync(
            [Fact("alpha", "Npgsql"), Fact("alpha", "Secret", TwinTrust.Quarantined), Fact("beta", "xunit", commit: null)],
            TestContext.Current.CancellationToken);
        var pages = new FixedPages(new TwinPageView("overview", [new TwinSentenceView("Alpha uses Npgsql.", "repo-file:Directory.Packages.props"), new TwinSentenceView("No source.", null)]));
        return (store, new TwinPaneService(store, pages, new NoTwinProjectTitles(), membership));
    }

    [Fact]
    public async Task Owner_pane_parses_in_the_client_twin_view_model()
    {
        var (_, pane) = await SeedAsync(null);
        var descriptor = await pane.BuildAsync(TwinViewer.Owner, TestContext.Current.CancellationToken);

        var model = new TwinPaneViewModel(descriptor);

        Assert.Equal(["alpha", "beta"], model.Projects.Select(p => p.ProjectId));
        var alpha = model.Projects[0];
        Assert.Equal(2, alpha.Facts.Count);
        Assert.Equal("overview", Assert.Single(alpha.Pages).Page);
        Assert.Contains(alpha.Pages[0].Sentences, s => s.SourceRef is null);
        Assert.Contains(model.Projects[1].Facts, f => f.SourceRefs.Any(r => r.Commit is null));
    }

    [Fact]
    public async Task Quarantined_facts_are_for_the_owner_only_and_trust_is_a_tier_label()
    {
        var membership = new StaticProjectMembership(new Dictionary<string, ProjectMembers>
        {
            ["alpha"] = new(new HashSet<string> { _agentId.ToString("D") }, new HashSet<string>()),
        });
        var (_, pane) = await SeedAsync(membership);
        var ct = TestContext.Current.CancellationToken;

        var owner = await pane.BuildAsync(TwinViewer.Owner, ct);
        var agent = await pane.BuildAsync(new TwinViewer(TwinViewerKind.Agent, _agentId.ToString("D")), ct);

        Assert.Equal(2, owner.Model.GetProperty("projects")[0].GetProperty("facts").GetArrayLength());
        var agentProjects = agent.Model.GetProperty("projects");
        Assert.Equal(1, agentProjects.GetArrayLength());
        var facts = agentProjects[0].GetProperty("facts");
        Assert.Equal(1, facts.GetArrayLength());
        Assert.Equal("T2", facts[0].GetProperty("trust").GetString());
    }

    [Fact]
    public async Task A_viewer_with_no_membership_source_or_an_unknown_kind_sees_no_project()
    {
        var (_, withoutMembership) = await SeedAsync(null);
        var ct = TestContext.Current.CancellationToken;

        var agent = await withoutMembership.BuildAsync(new TwinViewer(TwinViewerKind.Agent, _agentId.ToString("D")), ct);
        var none = await withoutMembership.BuildAsync(TwinViewer.None, ct);

        Assert.Equal(0, agent.Model.GetProperty("projects").GetArrayLength());
        Assert.Equal(0, none.Model.GetProperty("projects").GetArrayLength());
    }

    [Fact]
    public async Task Replace_project_supersedes_facts_a_rebuild_no_longer_produces()
    {
        var store = new InMemoryTwinFactStore();
        var ct = TestContext.Current.CancellationToken;
        await store.UpsertAsync([Fact("alpha", "A"), Fact("alpha", "B"), Fact("beta", "C")], ct);

        await store.ReplaceProjectAsync("alpha", [Fact("alpha", "A")], ct);
        await store.MarkProjectStaleAsync("beta", ct);

        var alpha = await store.ListAsync("alpha", ct);
        Assert.Equal(TwinFactState.Active, alpha.Single(f => f.Subject == "A").State);
        Assert.Equal(TwinFactState.Superseded, alpha.Single(f => f.Subject == "B").State);
        Assert.Equal(TwinFactState.Stale, (await store.ListAsync("beta", ct)).Single().State);
        await Assert.ThrowsAsync<ArgumentException>(() => store.ReplaceProjectAsync("alpha", [Fact("beta", "X")], ct));
    }

    [Fact]
    public async Task The_prose_fact_source_returns_only_active_facts()
    {
        var store = new InMemoryTwinFactStore();
        var ct = TestContext.Current.CancellationToken;
        await store.UpsertAsync([Fact("alpha", "A"), Fact("alpha", "B")], ct);
        await store.ReplaceProjectAsync("alpha", [Fact("alpha", "A")], ct);

        var records = await new StoreTwinFactSource(store).ReadFactsAsync("alpha", ct);

        Assert.Equal("A", Assert.Single(records).Subject);
    }

    [Fact]
    public void The_vault_page_reader_parses_a_rendered_page_back_into_sentences()
    {
        const string page = "---\nid: X\ntype: twin\ntitle: T\n---\n\n# T\n\nAlpha uses Npgsql. <!-- source: repo-file:a.props -->\n\nBare line.\n\n";

        var sentences = VaultTwinPageReader.ParseSentences(page);

        Assert.Equal(2, sentences.Count);
        Assert.Equal(new TwinSentenceView("Alpha uses Npgsql.", "repo-file:a.props"), sentences[0]);
        Assert.Null(sentences[1].SourceRef);
    }

    [Fact]
    public async Task The_component_registers_a_resolvable_pane_and_the_route_serves_it_for_the_caller()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITwinFactStore, InMemoryTwinFactStore>();
        new TwinComponent().AddServices(services, new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();
        var store = provider.GetRequiredService<ITwinFactStore>();
        await store.UpsertAsync([Fact("alpha", "Npgsql")], TestContext.Current.CancellationToken);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(provider.GetRequiredService<ITwinPane>());
        var app = builder.Build();
        Guid? seen = null;
        app.MapTwin((http, run) => run(http, (seen = Guid.NewGuid()).Value, http.Request.Headers["X-Kind"].ToString()));
        await app.StartAsync(TestContext.Current.CancellationToken);
        await using (app)
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

            using var ownerRequest = new HttpRequestMessage(HttpMethod.Get, "/twin");
            ownerRequest.Headers.Add("X-Kind", "owner");
            var owner = await client.SendAsync(ownerRequest, TestContext.Current.CancellationToken);
            using var doc = JsonDocument.Parse(await owner.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal(HttpStatusCode.OK, owner.StatusCode);
            Assert.Equal("bazaar.twin", doc.RootElement.GetProperty("kind").GetString());
            Assert.Equal(1, doc.RootElement.GetProperty("model").GetProperty("projects").GetArrayLength());

            using var strangerRequest = new HttpRequestMessage(HttpMethod.Get, "/twin");
            strangerRequest.Headers.Add("X-Kind", "robot");
            var stranger = await client.SendAsync(strangerRequest, TestContext.Current.CancellationToken);
            using var empty = JsonDocument.Parse(await stranger.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, empty.RootElement.GetProperty("model").GetProperty("projects").GetArrayLength());
            Assert.NotNull(seen);

            var post = await client.PostAsync("/twin", new StringContent(string.Empty), TestContext.Current.CancellationToken);
            Assert.NotEqual(HttpStatusCode.OK, post.StatusCode);
        }
    }
}
