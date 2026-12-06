using System.Net;
using System.Text.Json;
using Bazaar.Client.Dashboard;
using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Panes;
using Bazaar.Server.Dashboard.Gc;
using Bazaar.Server.Gc.Read;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Dashboard.Tests;

public class DashboardTests
{
    private static readonly DashboardViewer _viewer = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "owner");

    private sealed class Src(string id, string title, string value = "1", bool throws = false) : IDashboardSectionSource
    {
        public string SectionId => id;

        public Task<DashboardSectionResult?> ReadAsync(DashboardViewer viewer, DateTimeOffset? since, CancellationToken ct) =>
            throws
                ? throw new InvalidOperationException("boom")
                : Task.FromResult<DashboardSectionResult?>(new DashboardSectionResult(title, [new DashboardItem("n", value)]));
    }

    private sealed class Order(params string[] ids) : IDashboardOrderReader
    {
        public Task<IReadOnlyList<string>?> GetAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>?>(ids);
    }

    private sealed class Catch(params GcCatchUpItem[] items) : IGcCatchUpProvider
    {
        public GcPrincipal? Seen { get; private set; }

        public Task<IReadOnlyList<GcCatchUpItem>> GetAsync(GcPrincipal viewer, CancellationToken ct)
        {
            Seen = viewer;
            return Task.FromResult<IReadOnlyList<GcCatchUpItem>>(items);
        }
    }

    private static async Task<string[]> Titles(DashboardAssembler a) =>
        [.. (await a.AssembleAsync(_viewer, null, TestContext.Current.CancellationToken)).Select(s => s.Title)];

    [Fact]
    public async Task Without_a_gc_read_provider_the_unread_section_is_left_out()
    {
        var section = await new GcUnreadSource().ReadAsync(new DashboardViewer(Guid.NewGuid(), "human"), null, TestContext.Current.CancellationToken);

        Assert.Null(section);
    }

    [Fact]
    public async Task Default_order_follows_doc_27()
    {
        var a = new DashboardAssembler([
            new Src(DashboardSectionIds.BuildHealthUsage, "build"),
            new Src(DashboardSectionIds.UnreadMentions, "unread"),
            new Src(DashboardSectionIds.AwaitingYou, "awaiting"),
        ]);

        Assert.Equal(["awaiting", "unread", "build"], await Titles(a));
    }

    [Fact]
    public async Task Setting_order_wins_and_unlisted_sources_follow_in_default_order_then_unknown_last()
    {
        var a = new DashboardAssembler(
            [new Src("custom", "custom"), new Src(DashboardSectionIds.AwaitingYou, "awaiting"), new Src(DashboardSectionIds.UnreadMentions, "unread"), new Src(DashboardSectionIds.AgentsKanban, "board")],
            new Order(DashboardSectionIds.UnreadMentions, DashboardSectionIds.AgentsKanban));

        Assert.Equal(["unread", "board", "awaiting", "custom"], await Titles(a));
    }

    [Fact]
    public async Task Fewer_sources_still_works()
    {
        Assert.Empty(await Titles(new DashboardAssembler([])));
        Assert.Equal(["only"], await Titles(new DashboardAssembler([new Src(DashboardSectionIds.AgentsKanban, "only")])));
    }

    [Fact]
    public async Task A_failing_source_is_left_out()
    {
        var a = new DashboardAssembler([new Src(DashboardSectionIds.AwaitingYou, "bad", throws: true), new Src(DashboardSectionIds.UnreadMentions, "ok")]);

        Assert.Equal(["ok"], await Titles(a));
    }

    private static async Task<WebApplication> StartAsync(DashboardGuard guard, params IDashboardSectionSource[] sources)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        foreach (var s in sources)
        {
            builder.Services.AddSingleton(s);
        }

        new DashboardComponent().AddServices(builder.Services, builder.Configuration);
        var app = builder.Build();
        app.MapBazaarDashboard(guard);
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    private static readonly DashboardGuard _authed = (http, run) => run(http, _viewer);

    private static readonly DashboardGuard _anonymous = (http, _) =>
    {
        http.Response.Headers.WWWAuthenticate = "Bearer";
        return Task.FromResult(Results.Json(new { error = "unauthorized" }, statusCode: 401));
    };

    [Fact]
    public async Task Route_is_401_without_a_viewer()
    {
        await using var app = await StartAsync(_anonymous, new Src(DashboardSectionIds.AwaitingYou, "x"));

        var r = await app.GetTestClient().GetAsync("/dashboard/since-last-seen", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    [Fact]
    public async Task Route_returns_the_pane_model_the_real_client_parses()
    {
        var gc = new GcUnreadSource(new Catch(new GcCatchUpItem(Guid.NewGuid(), 5, 2, 3, 1)));
        await using var app = await StartAsync(_authed, gc, new Src(DashboardSectionIds.AwaitingYou, "Awaiting you", "4"));

        var r = await app.GetTestClient().GetAsync("/dashboard/since-last-seen?since=2026-11-29T00:00:00Z", TestContext.Current.CancellationToken);
        var json = await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using var doc = JsonDocument.Parse(json);
        var vm = new DashboardPaneViewModel(new PaneDescriptor(PaneKinds.Dashboard, "Dashboard", "dashboard", doc.RootElement.Clone()));
        Assert.Equal(["Awaiting you", GcUnreadSource.Title], vm.Sections.Select(s => s.Title));
        var unread = vm.Sections[1].Items;
        Assert.Equal([("Unread GCs", 1), ("Unread messages", 3), ("Unread mentions", 1)], unread.Select(i => (i.Label, i.Count!.Value)));
    }

    [Fact]
    public async Task Bad_since_is_400()
    {
        await using var app = await StartAsync(_authed);

        var r = await app.GetTestClient().GetAsync("/dashboard/since-last-seen?since=yesterday-ish", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Gc_source_maps_catch_up_to_counts_and_passes_the_viewer()
    {
        var catchUp = new Catch(
            new GcCatchUpItem(Guid.NewGuid(), 10, 4, 6, 2),
            new GcCatchUpItem(Guid.NewGuid(), 3, 0, 3, 0),
            new GcCatchUpItem(Guid.NewGuid(), 7, 7, 0, 0));

        var section = await new GcUnreadSource(catchUp).ReadAsync(_viewer, null, TestContext.Current.CancellationToken);

        Assert.NotNull(section);
        Assert.Equal("Unread and mentions", section.Title);
        Assert.Equal([("Unread GCs", "2"), ("Unread messages", "9"), ("Unread mentions", "2")], section.Items.Select(i => (i.Label, i.Value)));
        Assert.Equal(PrincipalKind.Owner, catchUp.Seen!.Kind);
        Assert.Equal(_viewer.Id, catchUp.Seen.Id);
    }

    [Fact]
    public async Task Gc_source_with_nothing_unread_reports_zeros()
    {
        var section = await new GcUnreadSource(new Catch()).ReadAsync(new DashboardViewer(Guid.NewGuid(), "agent"), null, TestContext.Current.CancellationToken);

        Assert.All(section!.Items, i => Assert.Equal("0", i.Value));
    }
}
