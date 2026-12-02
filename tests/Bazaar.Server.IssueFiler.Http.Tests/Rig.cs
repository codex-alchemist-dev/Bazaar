using System.Net.Http.Headers;
using System.Net.Http.Json;
using Bazaar.Contracts.IssueFiler;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Cdax.Telemetry.Redaction;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.IssueFiler.Http.Tests;

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

internal sealed class FakeSink(string id) : IIssueSink
{
    public List<string> Calls { get; } = [];

    public string LastTitle { get; private set; } = string.Empty;

    public string LastBody { get; private set; } = string.Empty;

    public string SinkId => id;

    public IssueSinkCapabilities Capabilities => (IssueSinkCapabilities)63;

    public ValueTask<SinkResult> CreateAsync(SinkTarget target, RenderedIssue issue, CancellationToken ct)
    {
        Calls.Add("create");
        LastTitle = issue.Title;
        LastBody = issue.Body;
        return ValueTask.FromResult(SinkResult.Success(new SinkRef(id, target.Destination, "100", "https://x/100")));
    }

    public ValueTask<SinkResult> CommentAsync(SinkRef issue, string body, CancellationToken ct) => ValueTask.FromResult(SinkResult.Success());

    public ValueTask<SinkResult> ReopenAsync(SinkRef issue, string comment, CancellationToken ct) => ValueTask.FromResult(SinkResult.Success());

    public ValueTask<SinkResult> CloseAsync(SinkRef issue, CloseReason reason, string? comment, CancellationToken ct) => ValueTask.FromResult(SinkResult.Success());

    public ValueTask<SinkRef?> FindByMarkerAsync(SinkTarget target, string marker, CancellationToken ct)
    {
        Calls.Add("find");
        return ValueTask.FromResult<SinkRef?>(null);
    }

    public ValueTask<SinkIssueState> ReadStateAsync(SinkRef issue, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class FakeLedger : IIssueLedgerWriter
{
    public List<LedgerAppend> Rows { get; } = [];

    public ValueTask<LedgerEntry> AppendAsync(LedgerAppend entry, CancellationToken ct)
    {
        Rows.Add(entry);
        return ValueTask.FromResult(new LedgerEntry(
            Rows.Count, entry.At, entry.Fingerprint, entry.SignalKind, entry.SourceId, entry.Event, entry.SinkId, entry.Destination,
            entry.ExternalId, entry.Url, entry.TemplateVersion, entry.Reason, entry.Actor.ToString(), entry.DetailHash, default));
    }
}

internal sealed class FakeGroups : IIssueGroupStore
{
    public Dictionary<string, IssueGroup> Items { get; } = [];

    public ValueTask<IssueGroup?> GetAsync(string fingerprint, CancellationToken ct) => ValueTask.FromResult(Items.GetValueOrDefault(fingerprint));

    public ValueTask<IssueGroup> RecordOccurrenceAsync(IssueSignal signal, CancellationToken ct) => throw new NotSupportedException();

    public ValueTask SetStatusAsync(string fingerprint, IssueGroupStatus status, CancellationToken ct) => ValueTask.CompletedTask;

    public ValueTask MarkCommentedAsync(string fingerprint, DateOnly day, CancellationToken ct) => ValueTask.CompletedTask;

    public ValueTask<IReadOnlyList<IssueGroup>> ListDeferredAsync(int max, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<IssueGroup>>([]);
}

internal sealed class FakeRefs : IIssueRefStore
{
    public Dictionary<(string, string, string), IssueRef> Items { get; } = [];

    public ValueTask<IssueRef?> GetAsync(string fingerprint, string sinkId, string destination, CancellationToken ct) =>
        ValueTask.FromResult(Items.GetValueOrDefault((fingerprint, sinkId, destination)));

    public ValueTask UpsertAsync(IssueRef reference, CancellationToken ct)
    {
        Items[(reference.Fingerprint, reference.SinkId, reference.Destination)] = reference;
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<IssueRef>> ListDueForSyncAsync(DateTimeOffset syncedBefore, int max, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<IssueRef>>([]);

    public ValueTask UpdateStateAsync(string fingerprint, string sinkId, string destination, bool closed, string? fixedInVersion, DateTimeOffset syncedAt, CancellationToken ct) =>
        ValueTask.CompletedTask;
}

internal sealed class FakeHolds : IIssueHoldStore
{
    public List<IssueHold> Items { get; } = [];

    public Dictionary<Guid, (Principal By, HoldDecision Decision)> Decided { get; } = [];

    public ValueTask CreateAsync(IssueHold hold, CancellationToken ct)
    {
        Items.Add(hold);
        return ValueTask.CompletedTask;
    }

    public ValueTask<IssueHold?> GetAsync(Guid holdId, CancellationToken ct) =>
        ValueTask.FromResult(Items.FirstOrDefault(h => h.HoldId == holdId && !Decided.ContainsKey(h.HoldId)));

    public ValueTask<IReadOnlyList<IssueHold>> ListPendingAsync(DateTimeOffset now, int max, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<IssueHold>>([.. Items.Where(h => !Decided.ContainsKey(h.HoldId) && h.ExpiresAt > now).Take(max)]);

    public ValueTask<bool> DecideAsync(Guid holdId, Principal decidedBy, HoldDecision decision, CancellationToken ct)
    {
        if (Decided.ContainsKey(holdId))
        {
            return ValueTask.FromResult(false);
        }

        Decided[holdId] = (decidedBy, decision);
        return ValueTask.FromResult(true);
    }

    public ValueTask<int> ExpireAsync(DateTimeOffset now, CancellationToken ct) => ValueTask.FromResult(0);
}

internal sealed class FakeRates : IIssueRateStore
{
    public ValueTask<bool> TryTakeAsync(string bucket, DateTimeOffset windowStart, int limit, CancellationToken ct) => ValueTask.FromResult(limit > 0);

    public ValueTask<int> CountAsync(string bucket, DateTimeOffset windowStart, CancellationToken ct) => ValueTask.FromResult(0);

    public ValueTask<int> PruneAsync(DateTimeOffset before, CancellationToken ct) => ValueTask.FromResult(0);
}

/// <summary>The routes over the real hold service and in-memory stores. Callers are named by bearer token.</summary>
internal sealed class Rig : IAsyncDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
    public static readonly Guid AliceId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid OwnerId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    public static readonly Principal Alice = Principal.User(AliceId.ToString("N"));

    private Rig()
    {
    }

    public IssueFilerOptions Options { get; } = new() { Enabled = true, Destination = "acme/repo" };

    public FakeSink Sink { get; private set; } = null!;

    public FakeLedger Ledger { get; } = new();

    public FakeGroups Groups { get; } = new();

    public FakeRefs Refs { get; } = new();

    public FakeHolds Holds { get; private set; } = null!;

    public WebApplication App { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    public static async Task<Rig> CreateAsync(bool withService = true)
    {
        var rig = new Rig();
        var clock = new FixedClock(Now);
        rig.Holds = new FakeHolds();
        rig.Sink = new FakeSink(rig.Options.SinkId);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddSingleton<TimeProvider>(clock);
        if (withService)
        {
            var service = new IssueHoldService(
                Microsoft.Extensions.Options.Options.Create(rig.Options), new IssueRedactionGate(new Redactor()), rig.Ledger, rig.Holds,
                rig.Groups, rig.Refs, new FakeRates(), [rig.Sink], clock);
            builder.Services.AddSingleton(service);
            builder.Services.AddSingleton<IIssueHoldStore>(rig.Holds);
            builder.Services.AddSingleton<IIssueGroupStore>(rig.Groups);
        }

        rig.App = builder.Build();
        rig.App.MapBazaarIssueFilerRoutes(GuardAsync);
        await rig.App.StartAsync(TestContext.Current.CancellationToken);
        rig.Client = rig.App.GetTestClient();
        return rig;
    }

    /// <summary>Adds a group and a pending hold for it, with already redacted text.</summary>
    public IssueHold AddHold(string fingerprint, string title = "Incident: vault is down", string body = "vault down\nprobe=vault", DateTimeOffset? expires = null)
    {
        Groups.Items[fingerprint] = new IssueGroup(
            fingerprint, "kodo.incident", new SignalScope("install", "self"), 1, Now, Now, null, null, null, IssueGroupStatus.Open);
        var hold = new IssueHold(Guid.NewGuid(), fingerprint, HoldReasons.ConsentAsk, title, body, Now, expires ?? Now.AddDays(7), null, null);
        Holds.Items.Add(hold);
        return hold;
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, string? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static async Task<IssueFilerReplyDto> ReplyAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync(IssueFilerJsonContext.Default.IssueFilerReplyDto, TestContext.Current.CancellationToken))!;

    public async ValueTask DisposeAsync() => await App.DisposeAsync();

    // Stands in for HttpCallerGuard.Guarded: a bearer name picks the principal, anything else is 401.
    private static Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        PrincipalRef? principal = token switch
        {
            "alice" => new PrincipalRef(AliceId, "human"),
            "owner" => new PrincipalRef(OwnerId, "owner"),
            "agent" => new PrincipalRef(Guid.NewGuid(), "agent"),
            _ => null,
        };
        return principal is null ? Task.FromResult(Results.StatusCode(StatusCodes.Status401Unauthorized)) : run(http, principal);
    }
}
