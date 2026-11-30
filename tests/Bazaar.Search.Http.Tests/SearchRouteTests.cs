using System.Globalization;
using System.Net;
using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Search;
using Bazaar.Search.Http;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bazaar.Search.Http.Tests;

/// <summary>The search route over a fixed search service and grant table, behind a stand-in for the host's guard.</summary>
public sealed class SearchRouteTests : IAsyncLifetime
{
    private static readonly Guid _alice = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static readonly Guid _bob = Guid.Parse("00000000-0000-7000-8000-0000000000b2");
    private static readonly Guid _readableGc = Guid.Parse("00000000-0000-7000-8000-00000000c001");
    private static readonly Guid _secretGc = Guid.Parse("00000000-0000-7000-8000-00000000c002");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WebApplication? _app;
    private HttpClient? _client;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }

    /// <summary>Returns the fixed hits and records the last query, so a test can check the scope and the over-fetch.</summary>
    private sealed class FixedSearch(IReadOnlyList<SearchHit> hits, bool available = true) : ISearchService
    {
        public SearchQuery? Last { get; private set; }

        public bool Available => available;

        public Task IndexAsync(SearchDocument doc, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<SearchHit>> QueryAsync(SearchQuery query, CancellationToken ct)
        {
            Last = query;
            return Task.FromResult(hits);
        }
    }

    /// <summary>Only alice may read the readable GC, through seq 5. Everything else is denied.</summary>
    private sealed class GrantTable : IGcReadAccess
    {
        public ValueTask<GcReadGrant> GetGrantAsync(Guid gcId, GcPrincipal viewer, CancellationToken ct) => ValueTask.FromResult(
            gcId == _readableGc && viewer.Id == _alice ? GcReadGrant.Through(5) : GcReadGrant.Denied);
    }

    // Seqs 1 and 5 are readable for alice; seq 9 is past her left_seq.
    private static readonly SearchHit[] _threeHits = [new("1", 0.9), new("5", 0.5), new("9", 0.1)];

    // Six readable-or-not candidates, so the clamp decides how many come back.
    private static readonly SearchHit[] _manyHits = [.. Enumerable.Range(1, 6).Select(i => new SearchHit(i.ToString(CultureInfo.InvariantCulture), 1.0 / i)), new SearchHit("9", 0.1)];

    // Stands in for HttpSurfaceEndpoints.Guarded: a bearer token names the principal, anything else is 401.
    private static Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var principal = header switch
        {
            "Bearer alice" => new PrincipalRef(_alice, "human"),
            "Bearer bob" => new PrincipalRef(_bob, "human"),
            _ => null,
        };
        return principal is null
            ? Task.FromResult(Results.StatusCode(StatusCodes.Status401Unauthorized))
            : run(http, principal);
    }

    private async Task StartAsync(
        ISearchService? search,
        Dictionary<string, string?>? settings = null,
        bool withGrants = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (settings is not null)
        {
            builder.Configuration.AddInMemoryCollection(settings);
        }

        builder.Services.AddRouting();
        builder.Services.AddBazaarSearchHttp(builder.Configuration);
        if (search is not null)
        {
            builder.Services.AddSingleton<ISearchService>(search);
        }

        if (withGrants)
        {
            builder.Services.AddSingleton<IGcReadAccess>(new GrantTable());
        }

        _app = builder.Build();
        _app.MapBazaarSearchRoutes(GuardAsync);
        await _app.StartAsync(Ct);
        _client = _app.GetTestClient();
    }

    private static HttpRequestMessage Get(string url, string? authorization = "Bearer alice")
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (authorization is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }

        return request;
    }

    private static async Task<long[]> SeqsAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return doc.RootElement.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("seq").GetInt64()).ToArray();
    }

    private static string Readable(string query = "q=hello") => $"/search?gc={_readableGc}&{query}";

    [Fact]
    public async Task Search_returns_only_readable_gcs_and_seqs()
    {
        var search = new FixedSearch(_threeHits);
        await StartAsync(search);

        var ok = await _client!.SendAsync(Get(Readable()), Ct);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        // Seq 9 is past the viewer's left_seq (5).
        var seqs = await SeqsAsync(ok);
        Assert.Equal([1L, 5L], seqs);

        // The query is scoped to the GC and over-fetches by four times the page size.
        Assert.Equal("gc:" + _readableGc.ToString("D"), search.Last!.Scope);
        Assert.Equal(50 * 4, search.Last.Limit);

        Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(Get($"/search?gc={_secretGc}&q=hello"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(Get(Readable(), "Bearer bob"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.SendAsync(Get($"/search?gc={_readableGc}"), Ct)).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer nope")]
    public async Task Requests_without_a_valid_token_are_rejected(string? authorization)
    {
        await StartAsync(new FixedSearch(_threeHits));

        var response = await _client!.SendAsync(Get(Readable(), authorization), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Bad_gc_or_query_parameters_are_rejected_before_searching()
    {
        var search = new FixedSearch(_threeHits);
        await StartAsync(search);

        Assert.Equal(HttpStatusCode.BadRequest, (await _client!.SendAsync(Get("/search?gc=not-a-guid&q=x"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.SendAsync(Get($"/search?gc={_readableGc}&q=" + new string('x', 201)), Ct)).StatusCode);
        Assert.Null(search.Last);
    }

    [Fact]
    public async Task A_nul_in_a_search_query_or_filter_is_a_400()
    {
        var search = new FixedSearch(_threeHits);
        await StartAsync(search);

        var response = await _client!.SendAsync(Get($"/search?gc={_readableGc}&q=hel%00lo"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(search.Last);
    }

    [Fact]
    public async Task Search_is_unavailable_without_a_search_service()
    {
        await StartAsync(search: null);

        var response = await _client!.SendAsync(Get(Readable()), Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Search_is_unavailable_when_the_provider_reports_not_available()
    {
        await StartAsync(new FixedSearch(_threeHits, available: false));

        var response = await _client!.SendAsync(Get(Readable()), Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Search_is_unavailable_without_a_gc_read_grant_service()
    {
        await StartAsync(new FixedSearch(_threeHits), withGrants: false);

        var response = await _client!.SendAsync(Get(Readable()), Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task The_operator_setting_under_bazaar_http_caps_the_hits_returned()
    {
        // The key is the one the HTTP surface always used, so operator configuration keeps working.
        await StartAsync(new FixedSearch(_manyHits), new Dictionary<string, string?> { ["Bazaar:Http:SearchMaxResults"] = "2" });

        var defaults = await SeqsAsync(await _client!.SendAsync(Get(Readable()), Ct));
        Assert.Equal([1L, 2L], defaults);
        var capped = await SeqsAsync(await _client.SendAsync(Get(Readable("q=hello&limit=10")), Ct));
        Assert.Equal([1L, 2L], capped);
        var one = await SeqsAsync(await _client.SendAsync(Get(Readable("q=hello&limit=1")), Ct));
        Assert.Equal([1L], one);
    }

    [Fact]
    public void Search_max_results_defaults_to_fifty_and_reads_the_shared_section()
    {
        var defaults = new ServiceCollection().AddBazaarSearchHttp(new ConfigurationBuilder().Build())
            .BuildServiceProvider().GetRequiredService<IOptions<SearchHttpOptions>>().Value;
        Assert.Equal(50, defaults.SearchMaxResults);

        var configured = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Http:SearchMaxResults"] = "7" }).Build();
        var bound = new ServiceCollection().AddBazaarSearchHttp(configured)
            .BuildServiceProvider().GetRequiredService<IOptions<SearchHttpOptions>>().Value;
        Assert.Equal(7, bound.SearchMaxResults);
    }

    [Fact]
    public void Search_max_results_must_be_at_least_one()
    {
        var validator = new SearchHttpOptionsValidator();
        Assert.True(validator.Validate(null, new SearchHttpOptions { SearchMaxResults = 1 }).Succeeded);
        Assert.True(validator.Validate(null, new SearchHttpOptions { SearchMaxResults = 0 }).Failed);

        var configured = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Http:SearchMaxResults"] = "0" }).Build();
        var provider = new ServiceCollection().AddBazaarSearchHttp(configured).BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<SearchHttpOptions>>().Value);
    }
}
