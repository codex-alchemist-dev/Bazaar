using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Bazaar.Contracts.Monitor;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Watchdog.Http.Tests;

/// <summary>The watchdog read routes over the real registry and detector on an injected clock (docs/design/75 section 5.2).</summary>
public sealed class WatchdogRouteTests : IAsyncLifetime
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider _time = new(_now);
    private readonly WatchdogOptions _options = new();
    private WatchdogRegistry _registry = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _registry = new WatchdogRegistry(_time, _options);
        _app = await BuildAsync(withReader: true);
        _client = _app.GetTestClient();
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private async Task<WebApplication> BuildAsync(bool withReader)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        if (withReader)
        {
            builder.Services.AddSingleton(_registry);
            builder.Services.AddSingleton<IWatchdogReader>(new WatchdogDetector(_registry, [], _time, _options));
        }

        var app = builder.Build();
        app.MapBazaarWatchdogRoutes(GuardAsync);
        await app.StartAsync(Ct);
        return app;
    }

    // Stands in for HttpCallerGuard.Guarded: a bearer name picks the principal, anything else is 401.
    private static Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        PrincipalRef? principal = token switch
        {
            "owner" => new PrincipalRef(Guid.NewGuid(), "owner"),
            "human" => new PrincipalRef(Guid.NewGuid(), "human"),
            "agent" => new PrincipalRef(Guid.NewGuid(), "agent"),
            _ => null,
        };
        return principal is null ? Task.FromResult(Results.StatusCode(StatusCodes.Status401Unauthorized)) : run(http, principal);
    }

    private Task<HttpResponseMessage> GetAsync(string path, string? token, HttpClient? client = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return (client ?? _client).SendAsync(request, Ct);
    }

    private void Watch()
    {
        _registry.Register(new WatchedServiceDescriptor("turn-runner", "turns", Critical: true));
        _registry.Register(new WatchedServiceDescriptor("job-poller", "jobs"));
        _registry.Register(new WatchedServiceDescriptor("never-started", "jobs"));
        _registry.Kick("turn-runner", "i1", "0.1.0+aaa");
        _registry.Kick("turn-runner", "i2", "0.1.1+bbb");
        _registry.Kick("job-poller", "j1", "0.1.0+aaa");
    }

    [Fact]
    public void The_manifest_is_an_optional_read_only_adapter_over_the_watchdog()
    {
        var manifest = WatchdogHttpComponent.ManifestDefinition;
        Assert.Equal("watchdog-http", manifest.Id);
        Assert.Equal(ComponentKind.Adapter, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["watchdog"], manifest.DependsOn);
    }

    [Theory]
    [InlineData("/api/watchdog/v1/state")]
    [InlineData("/api/watchdog/v1/versions")]
    [InlineData("/api/watchdog/v1/boot")]
    public async Task An_anonymous_caller_is_unauthorised_and_an_agent_is_denied(string path)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(path, null)).StatusCode);

        var denied = await GetAsync(path, "agent");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(MonitorErrors.Denied, (await denied.Content.ReadFromJsonAsync(MonitorJsonContext.Default.MonitorErrorDto, Ct))!.Error);
    }

    [Fact]
    public async Task The_state_lists_every_instance_with_its_liveness_and_the_critical_flag()
    {
        Watch();
        _time.Advance(TimeSpan.FromSeconds(61));
        _registry.Kick("turn-runner", "i2", "0.1.1+bbb");

        var response = await GetAsync(WatchdogRoutes.State, "human");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var state = (await response.Content.ReadFromJsonAsync(MonitorJsonContext.Default.WatchdogStateDto, Ct))!;
        Assert.Equal(_time.GetUtcNow(), state.CheckedAt);
        var rows = state.Rows.ToDictionary(r => (r.ServiceId, r.InstanceId));
        Assert.Equal("silent", rows[("turn-runner", "i1")].Liveness);
        Assert.Equal("alive", rows[("turn-runner", "i2")].Liveness);
        Assert.Equal("silent", rows[("job-poller", "j1")].Liveness);
        Assert.Equal("unseen", rows[("never-started", string.Empty)].Liveness);
        Assert.True(rows[("turn-runner", "i1")].Critical);
        Assert.False(rows[("job-poller", "j1")].Critical);
        Assert.True(rows[("turn-runner", "i1")].SilentForSeconds > 60);
        Assert.Equal("0.1.0+aaa", rows[("turn-runner", "i1")].Version);
    }

    [Fact]
    public async Task The_owner_reads_the_same_state_and_an_empty_registry_reads_as_no_rows()
    {
        var empty = await GetAsync(WatchdogRoutes.State, "owner");
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        Assert.Empty((await empty.Content.ReadFromJsonAsync(MonitorJsonContext.Default.WatchdogStateDto, Ct))!.Rows);
    }

    [Fact]
    public async Task The_versions_list_every_distinct_version_per_service()
    {
        Watch();

        var response = await GetAsync(WatchdogRoutes.Versions, "owner");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var versions = (await response.Content.ReadFromJsonAsync(MonitorJsonContext.Default.WatchdogVersionsDto, Ct))!.Versions;
        Assert.Equal(["0.1.0+aaa", "0.1.1+bbb"], versions["turn-runner"].Order(StringComparer.Ordinal));
        Assert.Equal(["0.1.0+aaa"], versions["job-poller"]);
    }

    [Fact]
    public async Task The_boot_report_answers_unavailable_until_its_source_exists()
    {
        var response = await GetAsync(WatchdogRoutes.Boot, "owner");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(MonitorErrors.Unavailable, (await response.Content.ReadFromJsonAsync(MonitorJsonContext.Default.MonitorErrorDto, Ct))!.Error);
    }

    [Fact]
    public async Task Without_the_watchdog_reader_the_state_and_versions_answer_unavailable()
    {
        await using var bare = await BuildAsync(withReader: false);
        var client = bare.GetTestClient();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await GetAsync(WatchdogRoutes.State, "owner", client)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await GetAsync(WatchdogRoutes.Versions, "owner", client)).StatusCode);
    }

    [Fact]
    public async Task No_route_mutates_the_registry()
    {
        Watch();
        foreach (var path in new[] { WatchdogRoutes.State, WatchdogRoutes.Versions, WatchdogRoutes.Boot })
        {
            using var post = new HttpRequestMessage(HttpMethod.Post, path);
            post.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "owner");
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _client.SendAsync(post, Ct)).StatusCode);
        }
    }
}
