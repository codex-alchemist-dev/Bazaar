using System.Net;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Kodo.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Kodo.Tests;

public sealed class KodoControlTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private sealed class Source(KodoStatusSnapshotDto? latest, bool enabled = true) : IKodoStatusSource
    {
        public bool Enabled => enabled;

        public KodoStatusSnapshotDto? Latest => latest;

        public IReadOnlyList<KodoJournalEntryView> RecentJournal(int limit) => [];

        public KodoJournalProofView? JournalProof(long sequence) => null;
    }

    private sealed class Handler(KodoControlOutcome outcome) : IKodoControlHandler
    {
        public List<KodoControlRequest> Seen { get; } = [];

        public ValueTask<KodoControlOutcome> HandleAsync(KodoControlRequest request, CancellationToken cancellationToken)
        {
            Seen.Add(request);
            return ValueTask.FromResult(outcome);
        }
    }

    private sealed class Log : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private static KodoStatusSnapshotDto Snapshot(params KodoControlDto[] controls) =>
        new(KodoStatusSnapshotDto.CurrentSchemaVersion, 1, new KodoStatusDto("healthy", null, 90, DateTimeOffset.UnixEpoch, controls), null, []);

    private static async Task<WebApplication> Start(IKodoStatusSource source, IKodoControlHandler handler, Log? log, bool callerSet = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(source);
        builder.Services.AddSingleton(handler);
        if (log is not null)
        {
            builder.Services.AddSingleton<IAuditLog>(log);
        }
        var app = builder.Build();
        app.MapKodoControlsForTest(callerSet);
        await app.StartAsync(_ct);
        return app;
    }

    private static async Task<HttpResponseMessage> Post(WebApplication app, string control, string? key = "key-12345678")
    {
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/kodo/v1/controls/" + control) { Content = new StringContent("", Encoding.UTF8) };
        if (key is not null)
        {
            request.Headers.Add(KodoControlEndpoints.IdempotencyHeader, key);
        }

        return await http.SendAsync(request, _ct);
    }

    private static async Task<string> Code(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(_ct));
        return doc.RootElement.GetProperty("code").GetString()!;
    }

    [Fact]
    public async Task An_offered_enabled_control_is_handed_to_the_responder_and_audited()
    {
        var handler = new Handler(KodoControlOutcome.Accept("queued"));
        var log = new Log();
        await using var app = await Start(new Source(Snapshot(new KodoControlDto("restart", true, null))), handler, log);

        using var response = await Post(app, "restart");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        KodoControlRequest seen = Assert.Single(handler.Seen);
        Assert.Equal("restart", seen.Control);
        Assert.Equal("key-12345678", seen.IdempotencyKey);
        Assert.Equal("owner", seen.Caller.Kind);
        Assert.Equal(["kodo.control.requested", "kodo.control.accepted"], log.Entries.Select(e => e.Kind));
    }

    [Fact]
    public async Task With_no_audit_log_the_control_is_refused_and_never_reaches_the_responder()
    {
        var handler = new Handler(KodoControlOutcome.Accept("queued"));
        await using var app = await Start(new Source(Snapshot(new KodoControlDto("restart", true, null))), handler, log: null);

        using var response = await Post(app, "restart");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("audit_unavailable", await Code(response));
        Assert.Empty(handler.Seen);
    }

    [Fact]
    public async Task A_control_the_server_does_not_offer_is_refused_and_never_reaches_the_responder()
    {
        var handler = new Handler(KodoControlOutcome.Accept("queued"));
        var log = new Log();
        await using var app = await Start(new Source(Snapshot(new KodoControlDto("restart", false, "Frozen by an incident"))), handler, log);

        using var disabled = await Post(app, "restart");
        using var absent = await Post(app, "rollback");

        Assert.Equal(HttpStatusCode.Conflict, disabled.StatusCode);
        Assert.Equal("control_not_offered", await Code(disabled));
        Assert.Equal(HttpStatusCode.Conflict, absent.StatusCode);
        Assert.Empty(handler.Seen);
        Assert.All(log.Entries, e => Assert.Equal("kodo.control.refused", e.Kind));
    }

    [Fact]
    public async Task The_default_handler_refuses_with_501_so_nothing_pretends_to_run()
    {
        var log = new Log();
        await using var app = await Start(new Source(Snapshot(new KodoControlDto("isolate", true, null))), new UnwiredKodoControlHandler(), log);

        using var response = await Post(app, "isolate");

        Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
        Assert.Equal("responder_not_wired", await Code(response));
    }

    [Fact]
    public async Task A_missing_or_bad_key_an_unknown_control_and_a_missing_caller_are_refused_first()
    {
        var handler = new Handler(KodoControlOutcome.Accept("queued"));
        var source = new Source(Snapshot(new KodoControlDto("restart", true, null)));
        await using var app = await Start(source, handler, new Log());
        await using var anonymous = await Start(source, handler, new Log(), callerSet: false);

        Assert.Equal(HttpStatusCode.BadRequest, (await Post(app, "restart", key: null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(app, "restart", key: "short")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(app, "format-disk")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(anonymous, "restart")).StatusCode);
        Assert.Empty(handler.Seen);
    }

    [Fact]
    public async Task A_switched_off_kodo_answers_404()
    {
        await using var app = await Start(new Source(null, enabled: false), new Handler(KodoControlOutcome.Accept("x")), new Log());

        Assert.Equal(HttpStatusCode.NotFound, (await Post(app, "restart")).StatusCode);
    }
}

internal static class KodoControlTestHost
{
    /// <summary>Maps the Kodo API with a guard that stands in for the host's: it sets an owner caller unless told not to.</summary>
    public static void MapKodoControlsForTest(this WebApplication app, bool callerSet) =>
        app.MapBazaarKodo(route => route.AddEndpointFilter(async (context, next) =>
        {
            if (callerSet)
            {
                context.HttpContext.Items[KodoControlEndpoints.CallerItem] = new KodoCaller(Guid.NewGuid(), "owner");
            }

            return await next(context);
        }));
}
