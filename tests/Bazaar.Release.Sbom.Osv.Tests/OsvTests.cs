using System.Net;
using System.Text;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Release.Sbom.Osv.Tests;

public sealed class OsvTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SbomComponent Pkg(string name, string version) => new(name, version, $"pkg:nuget/{name}@{version}", null, "MIT");

    private sealed class Handler(Func<HttpRequestMessage, string?, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];

        public static CancellationToken Current { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            Current = cancellationToken;
            return await respond(request, body);
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static (OsvAdvisorySource Source, Handler Handler, FakeTimeProvider Time) Make(Func<HttpRequestMessage, string?, Task<HttpResponseMessage>> respond, OsvOptions? options = null)
    {
        var handler = new Handler(respond);
        var time = new FakeTimeProvider();
        return (new OsvAdvisorySource(new HttpClient(handler), options ?? new OsvOptions(), time), handler, time);
    }

    private static Task<HttpResponseMessage> Osv(HttpRequestMessage r, string? body) => Task.FromResult(r.RequestUri!.AbsolutePath switch
    {
        "/v1/querybatch" => Json("{\"results\":[{\"vulns\":[{\"id\":\"GHSA-aaaa\"},{\"id\":\"CVE-2026-2\"}]}" + string.Concat(Enumerable.Repeat(",{}", System.Text.Json.JsonElement.Parse(body!).GetProperty("queries").GetArrayLength() - 1)) + "]}"),
        "/v1/vulns/GHSA-aaaa" => Json("{\"id\":\"GHSA-aaaa\",\"summary\":\"remote code execution\",\"database_specific\":{\"severity\":\"CRITICAL\"}}"),
        "/v1/vulns/CVE-2026-2" => Json("{\"id\":\"CVE-2026-2\",\"severity\":[{\"type\":\"CVSS_V3\",\"score\":\"CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:H/I:H/A:H\"}]}"),
        _ => Json("{}", HttpStatusCode.NotFound),
    });

    [Fact]
    public async Task Advisories_are_read_with_severity_from_the_record_word_or_the_cvss_vector_and_only_ids_and_versions_are_sent()
    {
        string? sent = null;
        var (source, _, _) = Make((r, b) =>
        {
            sent ??= b;
            return Osv(r, b);
        });

        var found = await source.FindAsync([Pkg("Lib", "1.0.0"), Pkg("Clean", "2.0.0")], Ct);

        Assert.Equal(2, found.Count);
        Assert.Equal(AdvisorySeverity.Critical, found.Single(a => a.Id == "GHSA-aaaa").Severity);
        Assert.Equal(AdvisorySeverity.Critical, found.Single(a => a.Id == "CVE-2026-2").Severity);
        Assert.All(found, a => Assert.Equal("Lib", a.PackageName));
        Assert.Equal("{\"queries\":[{\"package\":{\"name\":\"Lib\",\"ecosystem\":\"NuGet\"},\"version\":\"1.0.0\"},{\"package\":{\"name\":\"Clean\",\"ecosystem\":\"NuGet\"},\"version\":\"2.0.0\"}]}", sent);
    }

    [Fact]
    public async Task A_second_scan_inside_the_ttl_uses_the_cache_and_one_after_it_asks_again()
    {
        var (source, handler, time) = Make(Osv);
        await source.FindAsync([Pkg("Lib", "1.0.0")], Ct);
        var first = handler.Calls.Count;

        await source.FindAsync([Pkg("Lib", "1.0.0")], Ct);
        Assert.Equal(first, handler.Calls.Count);

        time.Advance(TimeSpan.FromHours(7));
        await source.FindAsync([Pkg("Lib", "1.0.0")], Ct);
        Assert.Equal(first * 2, handler.Calls.Count);
    }

    [Fact]
    public async Task A_stale_cache_is_not_served_when_the_feed_is_down()
    {
        var down = false;
        var (source, _, time) = Make((r, b) => down ? Task.FromResult(Json("{}", HttpStatusCode.ServiceUnavailable)) : Osv(r, b));
        await source.FindAsync([Pkg("Lib", "1.0.0")], Ct);
        down = true;
        time.Advance(TimeSpan.FromHours(7));

        await Assert.ThrowsAsync<SbomException>(async () => await source.FindAsync([Pkg("Lib", "1.0.0")], Ct));
    }

    [Theory]
    [InlineData(500)]
    [InlineData(404)]
    public async Task An_http_error_holds_the_scan(int code)
    {
        var (source, _, _) = Make((_, _) => Task.FromResult(Json("{}", (HttpStatusCode)code)));

        await Assert.ThrowsAsync<SbomException>(async () => await source.FindAsync([Pkg("Lib", "1.0.0")], Ct));
    }

    [Fact]
    public async Task Bad_json_a_wrong_result_count_a_paged_answer_and_an_unsafe_id_all_hold_the_scan()
    {
        foreach (var answer in new[] { "not json", "{\"results\":[]}", "{\"results\":[{\"next_page_token\":\"x\"}]}", "{\"results\":[{\"vulns\":[{\"id\":\"../x\"}]}]}" })
        {
            var (source, _, _) = Make((_, _) => Task.FromResult(Json(answer)));
            await Assert.ThrowsAsync<SbomException>(async () => await source.FindAsync([Pkg("Lib", "1.0.0")], Ct));
        }
    }

    [Fact]
    public async Task A_slow_feed_times_out_and_holds_instead_of_waiting()
    {
        var options = new OsvOptions { RequestTimeout = TimeSpan.FromMilliseconds(100), TotalBudget = TimeSpan.FromSeconds(1) };
        var (source, _, _) = Make(async (_, _) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), Handler.Current);
            return Json("{}");
        }, options);

        await Assert.ThrowsAsync<SbomException>(async () => await source.FindAsync([Pkg("Lib", "1.0.0")], Ct));
    }

    [Fact]
    public async Task Too_many_detail_lookups_and_an_oversized_answer_hold_the_scan()
    {
        var (many, _, _) = Make(Osv, new OsvOptions { MaxDetailLookups = 1 });
        await Assert.ThrowsAsync<SbomException>(async () => await many.FindAsync([Pkg("Lib", "1.0.0"), Pkg("Clean", "2.0.0")], Ct));

        var (big, _, _) = Make((_, _) => Task.FromResult(Json("{\"results\":[{}]," + new string(' ', 5000) + "}")), new OsvOptions { MaxResponseBytes = 2048 });
        await Assert.ThrowsAsync<SbomException>(async () => await big.FindAsync([Pkg("Lib", "1.0.0")], Ct));
    }

    [Fact]
    public async Task The_feed_is_used_in_batches()
    {
        var batches = 0;
        var (source, _, _) = Make((r, b) =>
        {
            if (r.RequestUri!.AbsolutePath == "/v1/querybatch")
            {
                batches++;
                var n = System.Text.Json.JsonElement.Parse(b!).GetProperty("queries").GetArrayLength();
                return Task.FromResult(Json("{\"results\":[" + string.Join(',', Enumerable.Repeat("{}", n)) + "]}"));
            }

            return Osv(r, b);
        }, new OsvOptions { BatchSize = 2 });

        var found = await source.FindAsync([.. Enumerable.Range(1, 5).Select(i => Pkg("P" + i, "1.0.0"))], Ct);

        Assert.Empty(found);
        Assert.Equal(3, batches);
    }

    [Theory]
    [InlineData("CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:H/I:H/A:H", 9.8)]
    [InlineData("CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:C/C:H/I:H/A:H", 10.0)]
    [InlineData("CVSS:3.1/AV:L/AC:L/PR:L/UI:N/S:U/C:H/I:N/A:N", 5.5)]
    [InlineData("CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:N/I:N/A:N", 0.0)]
    public void The_cvss_v3_base_score_matches_the_specification(string vector, double expected)
    {
        Assert.Equal(expected, Cvss.BaseScore(vector));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("CVSS:4.0/AV:N")]
    [InlineData("CVSS:3.1/AV:X/AC:L/PR:N/UI:N/S:U/C:H/I:H/A:H")]
    [InlineData("CVSS:3.1/AV:N")]
    public void An_unreadable_vector_has_no_score_and_so_never_blocks(string? vector)
    {
        Assert.Null(Cvss.BaseScore(vector));
    }

    [Theory]
    [InlineData("https://api.osv.dev", true)]
    [InlineData("https://mirror.example/osv", true)]
    [InlineData("http://127.0.0.1:8080", true)]
    [InlineData("http://api.osv.dev", false)]
    [InlineData("https://user:pw@api.osv.dev", false)]
    public void The_endpoint_must_be_https_or_loopback_without_credentials(string url, bool ok)
    {
        var options = new OsvOptions { BaseUrl = new Uri(url) };

        if (ok)
        {
            options.Validate();
        }
        else
        {
            Assert.Throws<ArgumentException>(options.Validate);
        }
    }
}
