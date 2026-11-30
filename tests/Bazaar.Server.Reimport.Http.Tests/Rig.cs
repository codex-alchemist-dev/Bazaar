using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Bazaar.Contracts.Reimport;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Reimport.Http.Tests;

internal sealed class RecordingAudit : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        lock (Entries)
        {
            Entries.Add(e);
        }

        return Task.CompletedTask;
    }
}

internal sealed class Verifier(Guid accepted) : ISnapshotTokenVerifier
{
    public ValueTask<TokenVerification> VerifyAsync(string token, DateTimeOffset now, CancellationToken ct) =>
        ValueTask.FromResult(token == accepted.ToString("D") ? TokenVerification.Ok(accepted) : TokenVerification.Rejected("forged"));
}

internal sealed class CleanScanner : IReimportContentScanner
{
    public ValueTask<ScanVerdict> ScanAsync(ReimportSubmission submission, CancellationToken ct) => ValueTask.FromResult(new ScanVerdict(true));
}

internal sealed class OnBehalf(bool allow) : IOnBehalfOfAuthorizer
{
    public ValueTask<bool> MayActForAsync(Principal decidedBy, Principal onBehalfOf, CancellationToken ct) => ValueTask.FromResult(allow);
}

internal sealed class Settings : IReimportSettings
{
    public bool CommitCleanFirst => true;

    public int SessionTtlDays => 30;

    public bool AllowOnBehalfOf => true;

    public int MaxConflictsPerSession => 20000;
}

/// <summary>An in-place target over a dictionary of objects.</summary>
internal sealed class TaskTarget : IReimportTarget
{
    public Dictionary<string, Dictionary<string, string?>> Objects { get; } = [];

    public List<(string Id, string Field, string? Value, Principal Actor, string Via)> Writes { get; } = [];

    public string Kind => "task";

    public TargetWriteMode Mode => TargetWriteMode.InPlaceVersioned;

    public IFieldProjection Projection => IdentityFieldProjection.Instance;

    public IReadOnlySet<ConflictChoice> ConflictChoices { get; } =
        new HashSet<ConflictChoice> { ConflictChoice.TakeTheirs, ConflictChoice.KeepOurs, ConflictChoice.ManualValue };

    public ValueTask<bool> IsWritableAsync(string targetId, CancellationToken ct) => ValueTask.FromResult(true);

    public ValueTask<IReadOnlyDictionary<string, string?>> ReadOursAsync(string targetId, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyDictionary<string, string?>>(new Dictionary<string, string?>(Objects[targetId], StringComparer.Ordinal));

    public ValueTask<WriteResult> ApplyAsync(
        string targetId, IReadOnlyDictionary<string, string?> fields, Principal actor, ReimportAttribution attribution, CancellationToken ct)
    {
        foreach (var (field, value) in fields)
        {
            Objects[targetId][field] = value;
            Writes.Add((targetId, field, value, actor, attribution.Via));
        }

        return ValueTask.FromResult(WriteResult.Written("v" + Writes.Count));
    }
}

/// <summary>The routes over the real re-import service, in-memory stores and a fake target. Callers are named by bearer token.</summary>
internal sealed class Rig : IAsyncDisposable
{
    public static readonly Guid AliceId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid BobId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid OwnerId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Principal Alice = Principal.User(AliceId.ToString("N"));

    private readonly Guid _tokenId = Guid.NewGuid();

    private Rig()
    {
    }

    public TaskTarget Target { get; } = new();

    public RecordingAudit Audit { get; } = new();

    public InMemorySnapshotStore Snapshots { get; } = new();

    public InMemoryReimportSessionStore Sessions { get; } = new();

    public WebApplication App { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    public ReimportService? Service { get; private set; }

    public static async Task<Rig> CreateAsync(bool withService = true, bool allowOnBehalf = true)
    {
        var rig = new Rig();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        if (withService)
        {
            rig.Service = new ReimportService(
                [rig.Target], rig.Snapshots, rig.Sessions, new Verifier(rig._tokenId), new CleanScanner(), new OnBehalf(allowOnBehalf), new Settings(), rig.Audit);
            builder.Services.AddSingleton<IReimportService>(rig.Service);
        }

        rig.App = builder.Build();
        rig.App.MapBazaarReimportRoutes(GuardAsync);
        await rig.App.StartAsync(TestContext.Current.CancellationToken);
        rig.Client = rig.App.GetTestClient();
        return rig;
    }

    /// <summary>Submits a two-record re-import for Alice: both tasks conflict on <c>title</c>, in group <c>g</c> (record 1) and <c>g</c> (record 2).</summary>
    public async Task<ReimportSession> SubmitConflictsAsync(string? secondGroup = "g")
    {
        foreach (var id in new[] { "t1", "t2" })
        {
            Target.Objects[id] = new Dictionary<string, string?>(StringComparer.Ordinal) { ["title"] = "Ours-" + id };
        }

        await Snapshots.PutAsync(
            new ReimportSnapshot(
                Guid.NewGuid(), _tokenId, "export-run", "run-1", DateTimeOffset.UtcNow, Principal.User("owner"), null,
                [
                    new SnapshotItem("task", "t1", "v0", new Dictionary<string, string?> { ["title"] = "Base" }),
                    new SnapshotItem("task", "t2", "v0", new Dictionary<string, string?> { ["title"] = "Base" }),
                ]),
            TestContext.Current.CancellationToken);
        var submission = new ReimportSubmission(
            Alice, _tokenId.ToString("D"), "sha256-abcdef012345",
            [
                new ReimportRecord("task", "t1", new Dictionary<string, string?> { ["title"] = "Theirs-t1" }, "g"),
                new ReimportRecord("task", "t2", new Dictionary<string, string?> { ["title"] = "Theirs-t2" }, secondGroup),
            ]);
        return await Service!.SubmitAsync(submission, TestContext.Current.CancellationToken);
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is DecideRequestDto decide)
        {
            request.Content = JsonContent.Create(decide, ReimportJsonContext.Default.DecideRequestDto);
        }
        else if (body is GroupDecideRequestDto group)
        {
            request.Content = JsonContent.Create(group, ReimportJsonContext.Default.GroupDecideRequestDto);
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static async Task<ReimportReplyDto> ReplyAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync(ReimportJsonContext.Default.ReimportReplyDto, TestContext.Current.CancellationToken))!;

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        Service?.Dispose();
    }

    // Stands in for HttpCallerGuard.Guarded: a bearer name picks the principal, anything else is 401.
    private static Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        PrincipalRef? principal = token switch
        {
            "alice" => new PrincipalRef(AliceId, "human"),
            "bob" => new PrincipalRef(BobId, "human"),
            "owner" => new PrincipalRef(OwnerId, "owner"),
            "agent" => new PrincipalRef(Guid.NewGuid(), "agent"),
            _ => null,
        };
        return principal is null ? Task.FromResult(Results.StatusCode(StatusCodes.Status401Unauthorized)) : run(http, principal);
    }
}
