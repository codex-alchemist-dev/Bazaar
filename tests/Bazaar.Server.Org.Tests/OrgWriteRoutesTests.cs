using System.Net;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Org.Data;
using Bazaar.Testing.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Org.Tests;

/// <summary>
/// The owner write routes (doc 24 section 2) on a loopback Kestrel over real PostgreSQL. The guard is a test double that does what the
/// host guard does: a refusal is returned as it is, and an owner actor is put into the request items.
/// </summary>
public sealed class OrgWriteRoutesTests(OrgDb db) : IClassFixture<OrgDb>, IAsyncLifetime
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly RecordingGc _gc = new();
    private readonly Guid _owner = Guid.CreateVersion7();
    private readonly Guid _alice = Guid.CreateVersion7();
    private readonly Guid _bob = Guid.CreateVersion7();
    private readonly Guid _carol = Guid.CreateVersion7();
    private readonly Guid _project = Guid.CreateVersion7();
    private readonly Guid _noticeGc = Guid.CreateVersion7();

    private OrgActor? _actor;
    private bool _refuse;
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    private OrgRelationRepository Repo => new(db.DataSource);

    public async ValueTask InitializeAsync()
    {
        _actor = new OrgActor(AuthorKind.Owner, _owner);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var time = new FakeTimeProvider(_now);
        var store = Repo;
        builder.Services.AddSingleton<IOrgRelationStore>(store);
        builder.Services.AddSingleton(new OrgLoanService(store, _gc, time));
        builder.Services.AddSingleton(new OrgReportsToService(store, time));
        builder.Services.AddSingleton<IOrgDirectory>(new FakeDirectory(_alice, _bob, _carol));

        _app = builder.Build();
        _app.MapCompanyOrgWrites(http => ValueTask.FromResult(Guard(http)));
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    /// <summary>The host guard's behaviour in miniature: a refusal wins, and the owner actor is set when the principal is the owner.</summary>
    private IResult? Guard(HttpContext http)
    {
        if (_refuse)
        {
            return Results.Text("""{"error":"owner_only"}""", "application/json", statusCode: StatusCodes.Status403Forbidden);
        }

        if (_actor is { } actor)
        {
            http.Items[OrgWriteRoutes.ActorItem] = actor;
        }

        return null;
    }

    private Task<HttpResponseMessage> PostAsync(string path, string body) =>
        _http.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"), Ct);

    private static string Quote(Guid id) => $"\"{id:D}\"";

    private string LoanBody(Guid lent, Guid lead, DateTimeOffset? endsAt = null) =>
        $$"""
        {"fromAgentId":{{Quote(lent)}},"toAgentId":{{Quote(lead)}},"projectId":{{Quote(_project)}},"noticeGcId":{{Quote(_noticeGc)}},"startsAt":"{{_now:O}}"{{(endsAt is { } end ? $",\"endsAt\":\"{end:O}\"" : "")}}}
        """;

    private static string ReportsToBody(Guid from, Guid to, Guid? project) =>
        $$"""{"fromAgentId":{{Quote(from)}},"toAgentId":{{Quote(to)}},"projectId":{{(project is { } p ? Quote(p) : "null")}}}""";

    private static JsonElement Parse(string json) => JsonElement.Parse(json);

    private async Task<Guid> StartLoanAsync(Guid lent, Guid lead)
    {
        using var response = await PostAsync(OrgWriteRoutes.LoansPath, LoanBody(lent, lead));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Parse(await response.Content.ReadAsStringAsync(Ct)).GetProperty("id").GetGuid();
    }

    private static string EndPath(Guid id) => $"/company/org/loans/{id:D}/end";

    private static string EndBody(long version, Guid noticeGc) => $$"""{"expectedVersion":{{version}},"noticeGcId":{{Quote(noticeGc)}}}""";

    [Fact]
    public async Task Starting_a_loan_returns_201_with_the_edge_and_announces_it_once()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        using var response = await PostAsync(OrgWriteRoutes.LoansPath, LoanBody(_alice, _bob, _now.AddDays(14)));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var edge = Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("lent_to", edge.GetProperty("kind").GetString());
        Assert.Equal(_alice, edge.GetProperty("fromAgentId").GetGuid());
        Assert.Equal(_bob, edge.GetProperty("toAgentId").GetGuid());
        Assert.Equal(_project, edge.GetProperty("projectId").GetGuid());
        Assert.Equal(1, edge.GetProperty("version").GetInt64());
        Assert.Equal(JsonValueKind.Null, edge.GetProperty("endsAt").ValueKind);
        var line = Assert.Single(_gc.Requests);
        Assert.Equal(_noticeGc, line.GcId);
        Assert.Equal($"org:{edge.GetProperty("id").GetGuid():D}:loan_started", line.ClientMsgId);
    }

    [Fact]
    public async Task Ending_a_loan_returns_200_and_a_second_end_is_refused_with_409()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var id = await StartLoanAsync(_alice, _bob);

        using var ended = await PostAsync(EndPath(id), EndBody(1, _noticeGc));
        Assert.Equal(HttpStatusCode.OK, ended.StatusCode);
        var edge = Parse(await ended.Content.ReadAsStringAsync(Ct));
        Assert.Equal(JsonValueKind.String, edge.GetProperty("endsAt").ValueKind);
        Assert.Equal(2, edge.GetProperty("version").GetInt64());

        using var again = await PostAsync(EndPath(id), EndBody(2, _noticeGc));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("loan_not_editable", Parse(await again.Content.ReadAsStringAsync(Ct)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_second_live_loan_of_the_same_agent_to_the_same_project_is_refused_with_409()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await StartLoanAsync(_alice, _bob);

        using var response = await PostAsync(OrgWriteRoutes.LoansPath, LoanBody(_alice, _bob));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Ending_a_loan_that_does_not_exist_is_404()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        using var response = await PostAsync(EndPath(Guid.CreateVersion7()), EndBody(1, _noticeGc));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Reports_to_replace_ends_the_old_edge_and_keeps_one_live_edge()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        using var first = await PostAsync(OrgWriteRoutes.ReportsToPath, ReportsToBody(_alice, _bob, _project));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstId = Parse(await first.Content.ReadAsStringAsync(Ct)).GetProperty("id").GetGuid();

        using var replaced = await PostAsync(OrgWriteRoutes.ReportsToPath, ReportsToBody(_alice, _carol, _project));

        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var newEdge = Parse(await replaced.Content.ReadAsStringAsync(Ct));
        Assert.Equal("reports_to", newEdge.GetProperty("kind").GetString());
        Assert.Equal(_carol, newEdge.GetProperty("toAgentId").GetGuid());
        var rows = await Repo.ListByScopeAsync(_project, includeEnded: true, ct: Ct);
        var ended = rows.Single(r => r.Id == firstId);
        Assert.NotNull(ended.EndsAt);
        Assert.Equal(2, ended.Version);
        Assert.Equal([newEdge.GetProperty("id").GetGuid()], rows.Where(r => r.EndsAt is null).Select(r => r.Id));
        Assert.Empty(_gc.Requests);
    }

    [Fact]
    public async Task Setting_the_same_reports_to_edge_again_returns_200_and_writes_nothing()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        using var first = await PostAsync(OrgWriteRoutes.ReportsToPath, ReportsToBody(_alice, _bob, null));
        var firstId = Parse(await first.Content.ReadAsStringAsync(Ct)).GetProperty("id").GetGuid();

        using var again = await PostAsync(OrgWriteRoutes.ReportsToPath, ReportsToBody(_alice, _bob, null));

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(firstId, Parse(await again.Content.ReadAsStringAsync(Ct)).GetProperty("id").GetGuid());
        var live = (await Repo.ListByScopeAsync(null, ct: Ct)).Where(r => r.FromAgentId == _alice).ToList();
        Assert.Equal([firstId], live.Select(r => r.Id));
    }

    [Fact]
    public async Task A_reports_to_edge_that_closes_a_cycle_is_refused_with_409_and_changes_nothing()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        using var ab = await PostAsync(OrgWriteRoutes.ReportsToPath, ReportsToBody(_alice, _bob, _project));
        Assert.Equal(HttpStatusCode.OK, ab.StatusCode);

        using var closing = await PostAsync(OrgWriteRoutes.ReportsToPath, ReportsToBody(_bob, _alice, _project));

        Assert.Equal(HttpStatusCode.Conflict, closing.StatusCode);
        Assert.Equal("reports_to_cycle", Parse(await closing.Content.ReadAsStringAsync(Ct)).GetProperty("error").GetString());
        var live = (await Repo.ListByScopeAsync(_project, ct: Ct)).ToList();
        var edge = Assert.Single(live);
        Assert.Equal((_alice, _bob), (edge.FromAgentId, edge.ToAgentId));
    }

    [Theory]
    [InlineData(OrgWriteRoutesPath.Loans)]
    [InlineData(OrgWriteRoutesPath.EndLoan)]
    [InlineData(OrgWriteRoutesPath.ReportsTo)]
    public async Task A_non_owner_is_refused_with_403_by_the_guard(OrgWriteRoutesPath route)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        _refuse = true;

        using var response = await PostAsync(PathFor(route), BodyFor(route));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_gc.Requests);
    }

    [Theory]
    [InlineData(OrgWriteRoutesPath.Loans)]
    [InlineData(OrgWriteRoutesPath.EndLoan)]
    [InlineData(OrgWriteRoutesPath.ReportsTo)]
    public async Task A_request_without_an_owner_actor_is_refused_with_403_by_the_module(OrgWriteRoutesPath route)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        _actor = null;

        using var response = await PostAsync(PathFor(route), BodyFor(route));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_gc.Requests);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("")]
    [InlineData("""{"fromAgentId":"nope","toAgentId":"nope","projectId":null}""")]
    public async Task A_malformed_reports_to_body_is_400(string body)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        using var response = await PostAsync(OrgWriteRoutes.ReportsToPath, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_reports_to_body_without_projectId_is_400_not_company_wide()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        using var response = await PostAsync(OrgWriteRoutes.ReportsToPath, $$"""{"fromAgentId":{{Quote(_alice)}},"toAgentId":{{Quote(_bob)}}}""");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_loan_with_an_end_before_its_start_is_400()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        using var response = await PostAsync(OrgWriteRoutes.LoansPath, LoanBody(_alice, _bob, _now.AddDays(-1)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_gc.Requests);
    }

    [Fact]
    public async Task A_loan_end_with_a_bad_version_or_id_is_400()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var id = await StartLoanAsync(_alice, _bob);

        using var zeroVersion = await PostAsync(EndPath(id), EndBody(0, _noticeGc));
        using var badId = await PostAsync("/company/org/loans/not-a-guid/end", EndBody(1, _noticeGc));

        Assert.Equal(HttpStatusCode.BadRequest, zeroVersion.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badId.StatusCode);
    }

    [Fact]
    public async Task An_agent_that_is_not_listed_is_422_and_nothing_is_written()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var stranger = Guid.CreateVersion7();

        using var edge = await PostAsync(OrgWriteRoutes.ReportsToPath, ReportsToBody(stranger, _bob, null));
        using var loan = await PostAsync(OrgWriteRoutes.LoansPath, LoanBody(_alice, stranger));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, edge.StatusCode);
        Assert.Equal("unknown_agent", Parse(await edge.Content.ReadAsStringAsync(Ct)).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, loan.StatusCode);
        Assert.Empty(_gc.Requests);
    }

    [Fact]
    public async Task An_agent_reporting_to_itself_is_422()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        using var response = await PostAsync(OrgWriteRoutes.ReportsToPath, ReportsToBody(_alice, _alice, null));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    public enum OrgWriteRoutesPath
    {
        Loans,
        EndLoan,
        ReportsTo,
    }

    private static string PathFor(OrgWriteRoutesPath route) => route switch
    {
        OrgWriteRoutesPath.Loans => OrgWriteRoutes.LoansPath,
        OrgWriteRoutesPath.EndLoan => EndPath(Guid.CreateVersion7()),
        _ => OrgWriteRoutes.ReportsToPath,
    };

    private string BodyFor(OrgWriteRoutesPath route) => route switch
    {
        OrgWriteRoutesPath.Loans => LoanBody(_alice, _bob),
        OrgWriteRoutesPath.EndLoan => EndBody(1, _noticeGc),
        _ => ReportsToBody(_alice, _bob, null),
    };

    /// <summary>Records the GC lines the loan service asks for. The GC tables are not part of the org fixture.</summary>
    private sealed class RecordingGc : IGcLogWriter
    {
        public List<AppendRequest> Requests { get; } = [];

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new AppendResult(request.GcId, Requests.Count, Guid.CreateVersion7(), false, _now));
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class FakeDirectory(params Guid[] agents) : IOrgDirectory
    {
        public Task<IReadOnlyList<OrgDirectoryEntry>> ListProjectsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OrgDirectoryEntry>>([]);

        public Task<IReadOnlyList<OrgDirectoryEntry>> ListAgentsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OrgDirectoryEntry>>(agents.Select(id => new OrgDirectoryEntry(id, id.ToString("D"))).ToList());
    }
}
