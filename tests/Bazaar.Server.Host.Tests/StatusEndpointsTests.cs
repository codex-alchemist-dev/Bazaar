using System.Net;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Providers;
using Bazaar.Server.Status;
using Bazaar.Server.Status.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Host.Tests;

public sealed class StatusEndpointsTests
{
    private sealed class FakeCheck(bool ok) : IReadinessCheck
    {
        public string Name => "fake";

        public Task<ReadinessResult> CheckAsync(CancellationToken ct) => Task.FromResult(new ReadinessResult(Name, ok, ok ? null : "down"));
    }

    private static async Task<(WebApplication App, HttpClient Client, HostState State)> StartAsync(bool checkOk = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var state = new HostState(TimeProvider.System);
        builder.Services.AddSingleton(state);
        builder.Services.AddSingleton<IHostStartState>(state);
        builder.Services.AddSingleton(new ProviderCapabilityReport([]));
        builder.Services.AddSingleton<IReadinessCheck>(new FakeCheck(checkOk));
        var app = builder.Build();
        app.UseBazaarGetOnly();
        app.MapBazaarStatus();
        await app.StartAsync(TestContext.Current.CancellationToken);
        return (app, app.GetTestClient(), state);
    }

    [Fact]
    public async Task A_browser_gets_the_html_view_and_other_clients_get_json()
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            var ct = TestContext.Current.CancellationToken;
            using var browser = new HttpRequestMessage(HttpMethod.Get, "/status");
            browser.Headers.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.8");
            var page = await client.SendAsync(browser, ct);
            var json = await client.GetAsync("/status", ct);

            Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
            var html = await page.Content.ReadAsStringAsync(ct);
            Assert.Contains("Bazaar server status", html, StringComparison.Ordinal);
            Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("application/json", json.Content.Headers.ContentType?.MediaType);
        }
    }

    [Fact]
    public void The_html_view_escapes_provider_text()
    {
        var html = StatusPage.Render("1.0", "Beta", null, 5, ["<img src=x onerror=alert(1)>"]);

        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
        Assert.Contains("&lt;img", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Writes_are_refused_on_the_status_page_but_allowed_on_api_routes()
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            var status = await client.PostAsync("/health/live", new StringContent(string.Empty), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, status.StatusCode);

            var api = await client.PostAsync("/blobs", new StringContent(string.Empty), TestContext.Current.CancellationToken);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, api.StatusCode);

            var tiles = await client.PostAsync("/constellation/tiles", new StringContent(string.Empty), TestContext.Current.CancellationToken);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, tiles.StatusCode);

            var graph = await client.PostAsync("/constellation/graph", new StringContent("{}"), TestContext.Current.CancellationToken);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, graph.StatusCode);

            var talent = await client.PostAsync("/talent/templates/x/versions/1/tool-grant", new StringContent(string.Empty), TestContext.Current.CancellationToken);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, talent.StatusCode);
            var decision = await client.PostAsync("/community/drafts/11111111-1111-1111-1111-111111111111/decision", new StringContent(string.Empty), TestContext.Current.CancellationToken);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, decision.StatusCode);
            // The owner-only compliance routes take POST (doc 48 section 12): data-subject requests and fulfilment.
            foreach (var route in new[] { "/compliance/dsr", "/compliance/dsr/00000000-0000-7000-8000-000000000001/fulfil" })
            {
                var compliance = await client.PostAsync(route, new StringContent("{}"), TestContext.Current.CancellationToken);
                Assert.NotEqual(HttpStatusCode.MethodNotAllowed, compliance.StatusCode);
            }

            // The Company pane read routes are POST (doc 24 section 5): the clients' pane feeds post to them.
            foreach (var route in new[] { "/company/org", "/company/calendar", "/company/interrupts" })
            {
                var company = await client.PostAsync(route, new StringContent("{}"), TestContext.Current.CancellationToken);
                Assert.NotEqual(HttpStatusCode.MethodNotAllowed, company.StatusCode);
            }

            // The owner's approval decision, containment undo and the device enrolment routes are POST routes the clients call (doc 29, doc 32 section 5b).
            foreach (var route in new[] { "/approvals/11111111-1111-1111-1111-111111111111/decision", "/anomaly/containments/11111111-1111-1111-1111-111111111111/undo", "/enrol/challenge", "/enrol/complete", "/git/github/repos/acme/sample/prs/7/merge" })
            {
                var post = await client.PostAsync(route, new StringContent("{}"), TestContext.Current.CancellationToken);
                Assert.NotEqual(HttpStatusCode.MethodNotAllowed, post.StatusCode);
            }

            var pending = await client.PostAsync("/approvals/pending", new StringContent("{}"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, pending.StatusCode);

            var memory = await client.PostAsync("/company-memory/decisions", new StringContent(string.Empty), TestContext.Current.CancellationToken);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, memory.StatusCode);

            var pages = await client.PostAsync("/company-memory/pages", new StringContent(string.Empty), TestContext.Current.CancellationToken);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, pages.StatusCode);

            var delete = await client.DeleteAsync("/blobs", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, delete.StatusCode);
        }
    }

    [Fact]
    public async Task Settings_key_route_takes_put_but_the_list_and_other_methods_stay_closed()
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            var ct = TestContext.Current.CancellationToken;
            var put = await client.PutAsync("/settings/host.flag", new StringContent("{}"), ct);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, put.StatusCode);

            var putList = await client.PutAsync("/settings", new StringContent("{}"), ct);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, putList.StatusCode);

            var post = await client.PostAsync("/settings/host.flag", new StringContent("{}"), ct);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);

            var delete = await client.DeleteAsync("/settings/host.flag", ct);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, delete.StatusCode);
        }
    }

    [Fact]
    public async Task Admin_panel_paths_skip_the_get_only_gate_and_keep_their_own_method_table()
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            // No admin route is mapped in this host, so the request reaches routing (404), not the 405 of the status gate.
            var post = await client.PostAsync("/admin/api/signout", new StringContent(string.Empty), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        }
    }

    [Fact]
    public async Task Live_is_ok_even_before_startup_finishes()
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task Ready_is_503_until_started_then_200()
    {
        var (app, client, state) = await StartAsync();
        await using (app)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).StatusCode);
            state.MarkStarted();
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).StatusCode);
        }
    }

    [Fact]
    public async Task Ready_is_503_when_a_check_fails()
    {
        var (app, client, state) = await StartAsync(checkOk: false);
        await using (app)
        {
            state.MarkStarted();
            var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Contains("down", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        }
    }

    private sealed class HangingCheck : IReadinessCheck
    {
        public string Name => "hang";

        public Task<ReadinessResult> CheckAsync(CancellationToken ct) => new TaskCompletionSource<ReadinessResult>().Task;
    }

    /// <summary>Chaos finding F3: with Postgres frozen (SIGSTOP) /health/ready never answered.</summary>
    [Fact]
    public async Task Ready_is_503_when_a_check_hangs()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var state = new HostState(TimeProvider.System);
        state.MarkStarted();
        builder.Services.AddSingleton(state);
        builder.Services.AddSingleton<IHostStartState>(state);
        builder.Services.AddSingleton(new ProviderCapabilityReport([]));
        builder.Services.Configure<BazaarStatusOptions>(o => o.ReadinessCheckTimeout = TimeSpan.FromMilliseconds(200));
        builder.Services.AddSingleton<IReadinessCheck, HangingCheck>();
        await using var app = builder.Build();
        app.MapBazaarStatus();
        await app.StartAsync(TestContext.Current.CancellationToken);

        // Without the deadline the probe never answers; the wait turns that hang into a failure.
        var response = await app.GetTestClient().GetAsync("/health/ready", TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("timeout", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_reports_version_and_uptime()
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            var body = await client.GetStringAsync("/status", TestContext.Current.CancellationToken);
            Assert.Contains("uptime_seconds", body, StringComparison.Ordinal);
            Assert.Contains("version", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Healthz_does_not_exist()
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/healthz", TestContext.Current.CancellationToken)).StatusCode);
        }
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("PATCH")]
    public async Task Writes_are_rejected_with_405(string method)
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), "/status"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("/auth/refresh")]
    [InlineData("/auth/handoff")]
    [InlineData("/auth/signout")]
    public async Task Refresh_path_accepts_post(string path)
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            // No route is mapped in this test app, so the guard lets POST through and routing answers 404.
            var response = await client.PostAsync(path, new StringContent(string.Empty), TestContext.Current.CancellationToken);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        }
    }

    [Fact]
    public async Task Skills_routes_take_post_put_and_delete_but_not_patch()
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            // No Skills route is mapped in this test app, so a method the gate lets through reaches routing (404), not the gate's 405.
            var ct = TestContext.Current.CancellationToken;
            var digest = new string('a', 64);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, (await client.PostAsync("/skills/alpha/register", new StringContent("{}"), ct)).StatusCode);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, (await client.PostAsync($"/skills/alpha/versions/{digest}/approve", new StringContent("{}"), ct)).StatusCode);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, (await client.PutAsync($"/skills/alpha/grants/{Guid.NewGuid()}", null, ct)).StatusCode);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, (await client.DeleteAsync($"/skills/alpha/grants/{Guid.NewGuid()}", ct)).StatusCode);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PatchAsync("/skills/alpha/register", new StringContent("{}"), ct)).StatusCode);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PostAsync("/skillsx", new StringContent("{}"), ct)).StatusCode);
        }
    }

    [Fact]
    public async Task Memory_inbox_routes_take_post_but_not_put_delete_or_patch()
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            // Doc 08 section 7.7: the owner's decision and erase routes are POSTs. No route is mapped in this test app, so a method the gate lets through reaches routing (404).
            var ct = TestContext.Current.CancellationToken;
            var id = Guid.NewGuid();
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, (await client.PostAsync($"/memory/inbox/{id}/promote", new StringContent("{}"), ct)).StatusCode);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, (await client.PostAsync($"/memory/inbox/{id}/reject", new StringContent("{}"), ct)).StatusCode);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, (await client.PostAsync("/memory/erase", new StringContent("{}"), ct)).StatusCode);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PutAsync("/memory/erase", new StringContent("{}"), ct)).StatusCode);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.DeleteAsync($"/memory/inbox/{id}", ct)).StatusCode);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PostAsync("/memory/other", new StringContent("{}"), ct)).StatusCode);
        }
    }

    [Fact]
    public async Task Walkthrough_prefs_path_accepts_get_and_put_only()
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            // No route is mapped in this test app, so the guard lets GET and PUT through and routing answers 404.
            var get = await client.GetAsync("/prefs/walkthrough", TestContext.Current.CancellationToken);
            var put = await client.PutAsync("/prefs/walkthrough", new StringContent(string.Empty), TestContext.Current.CancellationToken);
            var post = await client.PostAsync("/prefs/walkthrough", new StringContent(string.Empty), TestContext.Current.CancellationToken);
            var delete = await client.DeleteAsync("/prefs/walkthrough", TestContext.Current.CancellationToken);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, get.StatusCode);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, put.StatusCode);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, delete.StatusCode);
        }
    }

    [Theory]
    [InlineData("PATCH", "/auth/refresh")]
    [InlineData("GET", "/auth/refresh")]
    [InlineData("GET", "/auth/handoff")]
    [InlineData("PATCH", "/auth/handoff")]
    [InlineData("PATCH", "/auth/signout")]
    [InlineData("GET", "/auth/signout")]
    [InlineData("POST", "/status")]
    [InlineData("PUT", "/status")]
    public async Task Other_methods_on_refresh_and_status_paths_are_405(string method, string path)
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("/setup/plans")]
    [InlineData("/setup/plans/abc/apply")]
    public async Task Setup_provisioning_paths_accept_post(string path)
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            // The setup component is not mapped in this test app, so the guard lets POST through and routing answers 404.
            var response = await client.PostAsync(path, new StringContent(string.Empty), TestContext.Current.CancellationToken);
            Assert.NotEqual(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        }
    }

    [Fact]
    public async Task Every_registered_route_is_get_only()
    {
        var (app, _, _) = await StartAsync();
        await using (app)
        {
            var endpoints = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
            Assert.NotEmpty(endpoints);
            foreach (var endpoint in endpoints)
            {
                var methods = endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods;
                Assert.Equal(["GET"], methods);
            }
        }
    }
}
