using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bazaar.Erasure.Abstractions;
using Bazaar.Server.Security.Audit;
using Cdax.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Compliance.Http.Tests;

public sealed class ComplianceRoutesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class MemoryStore : IDsrStore
    {
        private readonly Dictionary<Guid, DataSubjectRequest> _rows = [];

        public Task AddAsync(DataSubjectRequest request, CancellationToken ct = default) { _rows.Add(request.Id, request); return Task.CompletedTask; }

        public Task<DataSubjectRequest?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(_rows.GetValueOrDefault(id));

        public Task<bool> TryUpdateAsync(DataSubjectRequest request, DsrStatus expectedStatus, CancellationToken ct = default)
        {
            if (!_rows.TryGetValue(request.Id, out var c) || c.Status != expectedStatus)
                return Task.FromResult(false);
            _rows[request.Id] = request;
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<DataSubjectRequest>> ListAsync(DsrStatus? status, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DataSubjectRequest>>([.. _rows.Values.Where(r => status is null || r.Status == status).Take(limit)]);

        public Task<IReadOnlyList<DataSubjectRequest>> ListReceivedAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DataSubjectRequest>>([.. _rows.Values]);
    }

    private sealed class NullAudit : IAuditLog
    {
        public Task AppendAsync(AuditEntry e, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class DefaultsSettings : ISettingStore
    {
        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) => Task.FromResult(key.Default);

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Exporter : IDataSubjectExporter
    {
        public Task<DataSubjectExportResult> ExportAsync(Guid personId, string actor, CancellationToken ct = default) =>
            Task.FromResult(DataSubjectExportResult.Done("bundle-1", 2));
    }

    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(Action<IServiceCollection> configure)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        configure(builder.Services);
        var app = builder.Build();
        app.MapCompliance((http, run) =>
        {
            var kind = http.Request.Headers["X-Kind"].ToString();
            return kind.Length == 0 ? Task.FromResult(Results.StatusCode(401)) : run(http, Guid.Parse("11111111-1111-1111-1111-111111111111"), kind);
        });
        await app.StartAsync(Ct);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return (app, new HttpClient { BaseAddress = new Uri(address) });
    }

    private static void Full(IServiceCollection s)
    {
        s.AddSingleton(TimeProvider.System);
        s.AddSingleton<IDsrStore, MemoryStore>();
        s.AddSingleton<IAuditLog, NullAudit>();
        s.AddSingleton<ISettingStore, DefaultsSettings>();
        s.AddSingleton<IDataSubjectExporter, Exporter>();
        s.AddSingleton<IAccessReportBuilder, AccessReportBuilder>();
        s.AddSingleton<IComplianceReportGenerator, ComplianceReportGenerator>();
        s.AddSingleton<IDsrService, DsrService>();
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string? kind = "owner", string? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (kind is not null)
            req.Headers.Add("X-Kind", kind);
        if (body is not null)
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return client.SendAsync(req, Ct);
    }

    private static string Submit(string kind) => $$"""{"personId":"{{Guid.NewGuid()}}","kind":"{{kind}}"}""";

    public static TheoryData<string, string> Routes => new()
    {
        { "POST", "/compliance/dsr" },
        { "GET", "/compliance/dsr" },
        { "GET", "/compliance/dsr/22222222-2222-2222-2222-222222222222" },
        { "POST", "/compliance/dsr/22222222-2222-2222-2222-222222222222/fulfil" },
        { "GET", "/compliance/reports/gdpr-ropa" },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task A_caller_who_is_not_the_owner_gets_403_on_every_route(string method, string url)
    {
        var (app, client) = await StartAsync(Full);
        await using var _ = app;
        using var __ = client;

        foreach (var kind in new[] { "agent", "member", "device" })
        {
            var response = await SendAsync(client, new HttpMethod(method), url, kind, method == "POST" ? Submit("Export") : null);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, new HttpMethod(method), url, kind: null)).StatusCode);
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task A_missing_port_answers_503(string method, string url)
    {
        // Nothing composed: no engine, no report generator.
        var (app, client) = await StartAsync(_ => { });
        await using var _ = app;
        using var __ = client;

        var response = await SendAsync(client, new HttpMethod(method), url, body: method == "POST" ? Submit("Export") : null);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task An_engine_with_no_store_composed_answers_503_and_runs_nothing()
    {
        var (app, client) = await StartAsync(s =>
        {
            s.AddSingleton(TimeProvider.System);
            s.AddSingleton<IAuditLog, NullAudit>();
            s.AddSingleton<ISettingStore, DefaultsSettings>();
            s.AddSingleton<IDsrService, DsrService>();
        });
        await using var _ = app;
        using var __ = client;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(client, HttpMethod.Post, "/compliance/dsr", body: Submit("Deletion"))).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(client, HttpMethod.Get, "/compliance/dsr")).StatusCode);
    }

    [Fact]
    public async Task Owner_submits_lists_reads_and_fulfils_an_export()
    {
        var (app, client) = await StartAsync(Full);
        await using var _ = app;
        using var __ = client;

        var created = await SendAsync(client, HttpMethod.Post, "/compliance/dsr", body: Submit("Export"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var json = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = json.GetProperty("id").GetGuid();
        Assert.Equal("Open", json.GetProperty("status").GetString());
        Assert.Equal("Export", json.GetProperty("kind").GetString());
        Assert.False(json.GetProperty("overdue").GetBoolean());
        Assert.True(json.GetProperty("dueAt").GetDateTimeOffset() > json.GetProperty("receivedAt").GetDateTimeOffset().AddDays(29));

        var list = await (await SendAsync(client, HttpMethod.Get, "/compliance/dsr?status=open")).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(id, Assert.Single(list.GetProperty("requests").EnumerateArray()).GetProperty("id").GetGuid());

        var done = await SendAsync(client, HttpMethod.Post, $"/compliance/dsr/{id}/fulfil");
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        var result = await done.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("Completed", result.GetProperty("request").GetProperty("status").GetString());
        Assert.Equal("bundle-1", result.GetProperty("request").GetProperty("resultRef").GetString());

        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, HttpMethod.Post, $"/compliance/dsr/{id}/fulfil")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, $"/compliance/dsr/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(client, HttpMethod.Get, $"/compliance/dsr/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task A_deletion_posted_without_an_approval_comes_back_refused()
    {
        var (app, client) = await StartAsync(Full);
        await using var _ = app;
        using var __ = client;
        var created = await (await SendAsync(client, HttpMethod.Post, "/compliance/dsr", body: Submit("Deletion"))).Content.ReadFromJsonAsync<JsonElement>(Ct);

        var response = await SendAsync(client, HttpMethod.Post, $"/compliance/dsr/{created.GetProperty("id").GetGuid()}/fulfil");

        var result = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("Refused", result.GetProperty("request").GetProperty("status").GetString());
        Assert.Equal("approval_required", result.GetProperty("request").GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task An_access_request_returns_its_report_in_the_fulfil_response()
    {
        var (app, client) = await StartAsync(Full);
        await using var _ = app;
        using var __ = client;
        var created = await (await SendAsync(client, HttpMethod.Post, "/compliance/dsr", body: Submit("Access"))).Content.ReadFromJsonAsync<JsonElement>(Ct);

        var result = await (await SendAsync(client, HttpMethod.Post, $"/compliance/dsr/{created.GetProperty("id").GetGuid()}/fulfil")).Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal("Completed", result.GetProperty("request").GetProperty("status").GetString());
        var report = result.GetProperty("accessReport");
        Assert.False(report.GetProperty("recipientsConfigured").GetBoolean());
        Assert.Contains("data-inventory", report.GetProperty("missingSources").EnumerateArray().Select(e => e.GetString()));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("""{"personId":"00000000-0000-0000-0000-000000000000","kind":"Export"}""")]
    [InlineData("""{"personId":"11111111-1111-1111-1111-111111111111","kind":"Wipe"}""")]
    public async Task A_bad_submit_body_is_a_400(string body)
    {
        var (app, client) = await StartAsync(Full);
        await using var _ = app;
        using var __ = client;

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, HttpMethod.Post, "/compliance/dsr", body: body)).StatusCode);
    }

    [Fact]
    public async Task Reports_render_with_a_range_and_reject_a_bad_one_or_an_unknown_template()
    {
        var (app, client) = await StartAsync(Full);
        await using var _ = app;
        using var __ = client;

        var ok = await SendAsync(client, HttpMethod.Get, "/compliance/reports/soc2-controls?from=2026-01-01T00:00:00Z&to=2026-06-01T00:00:00Z");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var report = await ok.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("soc2-controls", report.GetProperty("templateId").GetString());
        Assert.Equal("Generated, not certified. Needs counsel review.", report.GetProperty("disclaimer").GetString());
        Assert.NotEmpty(report.GetProperty("missingSources").EnumerateArray());

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, HttpMethod.Get, "/compliance/reports/gdpr-ropa?from=2026-06-01&to=2026-01-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, HttpMethod.Get, "/compliance/reports/gdpr-ropa?from=yesterday")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(client, HttpMethod.Get, "/compliance/reports/hipaa")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/compliance/reports/gdpr-ropa")).StatusCode);
    }
}
