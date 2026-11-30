using System.Net;
using System.Net.Http.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.GcMetadata.Tests;

/// <summary>The DM access routes over the real flow and an in-memory store, behind a stand-in for the host's guard.</summary>
public sealed class DmAccessEndpointsTests : IAsyncLifetime
{
    private static readonly Guid _dm = Guid.Parse("00000000-0000-7000-8000-00000000d001");
    private static readonly Guid _otherDm = Guid.Parse("00000000-0000-7000-8000-00000000d002");
    private static readonly Guid _alice = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static readonly Guid _carol = Guid.Parse("00000000-0000-7000-8000-0000000000c3");
    private static readonly Guid _owner = Guid.Parse("00000000-0000-7000-8000-0000000000aa");
    private static readonly Guid _agent = Guid.Parse("00000000-0000-7000-8000-0000000000e5");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WebApplication? _app;
    private HttpClient? _client;
    private readonly InMemoryAccessRequestStore _store = new();
    private readonly List<AuditEntry> _audit = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
    }

    private sealed class Directory : IDmDirectory
    {
        public Task<DmInfo?> FindAsync(Guid gcId, CancellationToken ct) =>
            Task.FromResult(gcId == _dm ? new DmInfo(_dm, [_alice]) : null);
    }

    private sealed class Events : IDmAccessEvents
    {
        private long _seq = 10;

        public Task<long> AppendAsync(Guid gcId, string kind, Guid requestId, Guid requester, Guid actor, CancellationToken ct) =>
            Task.FromResult(++_seq);
    }

    private sealed class Audit(List<AuditEntry> sink) : IAuditLog
    {
        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            sink.Add(e);
            return Task.CompletedTask;
        }
    }

    // Stands in for HttpSurfaceEndpoints.Guarded: a bearer token names the principal and its kind, anything else is 401.
    private static Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run)
    {
        var principal = http.Request.Headers.Authorization.ToString() switch
        {
            "Bearer alice" => new PrincipalRef(_alice, "human"),
            "Bearer carol" => new PrincipalRef(_carol, "human"),
            "Bearer owner" => new PrincipalRef(_owner, "owner"),
            "Bearer agent" => new PrincipalRef(_agent, "agent"),
            _ => null,
        };
        return principal is null ? Task.FromResult(Results.StatusCode(StatusCodes.Status401Unauthorized)) : run(http, principal);
    }

    private async Task StartAsync(bool withService = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddSingleton<IGcAccessRequestStore>(_store);
        if (withService)
        {
            builder.Services.AddSingleton<IDmAccessService>(new DmAccessService(
                new Directory(), _store, new Events(), new Audit(_audit), null, new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero))));
        }

        _app = builder.Build();
        _app.MapBazaarDmAccessRoutes(GuardAsync);
        await _app.StartAsync(Ct);
        _client = _app.GetTestClient();
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token)
    {
        var request = new HttpRequestMessage(method, path);
        if (token is not null)
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        return _client!.SendAsync(request, Ct);
    }

    private static async Task<DmAccessReply> ReadAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync(DmAccessJsonContext.Default.DmAccessReply, Ct))!;

    private async Task<Guid> RequestAsCarolAsync()
    {
        var created = await SendAsync(HttpMethod.Post, DmAccessRoutes.Requests(_dm), "carol");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await ReadAsync(created)).Requests.Single().Id;
    }

    [Fact]
    public async Task A_request_is_filed_for_the_signed_in_caller_and_a_repeat_returns_the_pending_one()
    {
        await StartAsync();

        var id = await RequestAsCarolAsync();
        var again = await SendAsync(HttpMethod.Post, DmAccessRoutes.Requests(_dm), "carol");

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var reply = await ReadAsync(again);
        Assert.Equal("already_pending", reply.Outcome);
        Assert.Equal(id, reply.Requests.Single().Id);
        Assert.Equal(_carol, reply.Requests.Single().Requester);
    }

    [Fact]
    public async Task The_owner_approves_then_revokes_and_each_step_is_audited()
    {
        await StartAsync();
        var id = await RequestAsCarolAsync();

        var approved = await SendAsync(HttpMethod.Post, DmAccessRoutes.Approve(_dm, id), "owner");
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var granted = (await ReadAsync(approved)).Requests.Single();
        Assert.Equal(GcAccessStatus.Approved, granted.Status);
        Assert.NotNull(granted.DecidedSeq);

        var revoked = await SendAsync(HttpMethod.Post, DmAccessRoutes.Revoke(_dm, id), "owner");
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Equal(GcAccessStatus.Revoked, (await ReadAsync(revoked)).Requests.Single().Status);
        Assert.Contains(_audit, e => e.Kind == "dm.access.granted");
        Assert.Contains(_audit, e => e.Kind == "dm.access.revoked");
    }

    [Fact]
    public async Task The_owner_denies_a_pending_request()
    {
        await StartAsync();
        var id = await RequestAsCarolAsync();

        var denied = await SendAsync(HttpMethod.Post, DmAccessRoutes.Deny(_dm, id), "owner");

        Assert.Equal(HttpStatusCode.OK, denied.StatusCode);
        Assert.Equal("denied", (await ReadAsync(denied)).Outcome);
        Assert.Equal(GcAccessStatus.Denied, _store.Rows.Single().Status);
    }

    [Theory]
    [InlineData("carol")]
    [InlineData("alice")]
    [InlineData("agent")]
    public async Task Only_the_owner_decides_under_the_default_setting(string caller)
    {
        await StartAsync();
        var id = await RequestAsCarolAsync();

        var refused = await SendAsync(HttpMethod.Post, DmAccessRoutes.Approve(_dm, id), caller);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(GcAccessStatus.Pending, _store.Rows.Single().Status);
    }

    [Fact]
    public async Task The_pending_list_is_for_the_owner_and_a_request_from_another_dm_is_not_found()
    {
        await StartAsync();
        var id = await RequestAsCarolAsync();

        var listed = await ReadAsync(await SendAsync(HttpMethod.Get, DmAccessRoutes.Requests(_dm), "owner"));
        Assert.Equal(id, listed.Requests.Single().Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, DmAccessRoutes.Requests(_dm), "carol")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, DmAccessRoutes.Approve(_otherDm, id), "owner")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, DmAccessRoutes.Requests(_otherDm), "carol")).StatusCode);
    }

    [Fact]
    public async Task A_decided_request_cannot_be_decided_again_and_bad_ids_and_missing_credentials_are_refused()
    {
        await StartAsync();
        var id = await RequestAsCarolAsync();
        await SendAsync(HttpMethod.Post, DmAccessRoutes.Approve(_dm, id), "owner");

        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, DmAccessRoutes.Deny(_dm, id), "owner")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/gc/not-a-guid/dm-access/requests", "carol")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Post, DmAccessRoutes.Requests(_dm), null)).StatusCode);
    }

    [Fact]
    public async Task Without_the_flow_registered_the_routes_answer_unavailable()
    {
        await StartAsync(withService: false);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(HttpMethod.Post, DmAccessRoutes.Requests(_dm), "carol")).StatusCode);
    }
}
