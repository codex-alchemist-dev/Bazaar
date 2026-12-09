using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Bazaar.Approvals;
using Bazaar.Server.CredentialBroker.Postgres;
using Bazaar.Server.Identity;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.CredentialBroker.Grants.Tests;

/// <summary>The grant routes over the real approval service, the in-memory approval store and a real P-256 device key.</summary>
public sealed class GrantRouteTests : IAsyncLifetime
{
    private const string _deviceId = "device-1";
    private static readonly DateTimeOffset _now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeAuth : IConnectionAuthenticator
    {
        public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken cancellationToken) =>
            ValueTask.FromResult(credential?.Value switch
            {
                "owner" => AuthResult.Success(new PrincipalRef(_ownerId, "owner")),
                "agent" => AuthResult.Success(new PrincipalRef(Guid.NewGuid(), "agent")),
                "human" => AuthResult.Success(new PrincipalRef(Guid.NewGuid(), "human")),
                _ => AuthResult.Fail("no"),
            });
    }

    private sealed class RecordingWriter : IAgentGrantAdmin
    {
        public List<(string Agent, string Service, AgentGrant Grant, Guid Approval)> Grants { get; } = [];

        public List<(string Agent, string Service, Guid Id)> Revokes { get; } = [];

        public bool HasActive { get; set; } = true;

        public Guid LastGrantId { get; private set; }

        public Task<Guid> GrantAsync(string agentId, string service, AgentGrant grant, Guid approvalId, CancellationToken ct = default)
        {
            Grants.Add((agentId, service, grant, approvalId));
            LastGrantId = Guid.NewGuid();
            return Task.FromResult(LastGrantId);
        }

        public Task<bool> RevokeGrantAsync(string agentId, string service, Guid approvalId, CancellationToken ct = default)
        {
            Revokes.Add((agentId, service, approvalId));
            return Task.FromResult(HasActive);
        }
    }

    private sealed class FakeDetailWriter(string kind = "wag") : IGrantDetailWriter
    {
        public List<(Guid GrantId, string Body)> Saved { get; } = [];

        public bool Fail { get; set; }

        public string DetailKind => kind;

        public string? Check(CredentialKind baseKind, JsonElement body) =>
            baseKind != CredentialKind.OAuth ? "WAG detail needs an OAuth grant."
            : body.TryGetProperty("tokenEndpoint", out _) ? null : "tokenEndpoint is required.";

        public Task SaveAsync(Guid grantId, JsonElement body, CancellationToken ct = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("detail store down");
            }

            Saved.Add((grantId, body.GetRawText()));
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private static readonly Guid _ownerId = Guid.NewGuid();

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly InMemoryApprovalStore _store = new();
    private readonly InMemoryOwnerKeyRegistry _keys = new();
    private readonly RecordingWriter _writer = new();
    private readonly RecordingAudit _audit = new();
    private readonly FakeDetailWriter _detailWriter = new();
    private readonly FakeTimeProvider _time = new(_now);
    private ApprovalService _approvals = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _keys.Register(new OwnerDeviceKey("owner", _deviceId, _key.ExportSubjectPublicKeyInfo()));
        _approvals = new ApprovalService(_store, _keys, new InMemoryRateBucketStore(), new ApprovalOptions());
        _app = Build(services =>
        {
            services.AddSingleton<IApprovalStore>(_store);
            services.AddSingleton(_approvals);
            services.AddSingleton<IOwnerKeyRegistry>(_keys);
            services.AddSingleton<IAgentGrantAdmin>(_writer);
            services.AddSingleton<IAuditLog>(_audit);
            services.AddSingleton<IGrantDetailWriter>(_detailWriter);
        });
        await _app.StartAsync(Ct);
        _client = _app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        _key.Dispose();
        await _app.DisposeAsync();
    }

    private WebApplication Build(Action<IServiceCollection> seams)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.AddSingleton<IConnectionAuthenticator>(new FakeAuth());
        seams(builder.Services);
        builder.Services.AddSingleton(sp => new GrantApprovalService(
            sp.GetRequiredService<ApprovalService>(),
            sp.GetRequiredService<IApprovalStore>(),
            sp.GetRequiredService<IOwnerKeyRegistry>(),
            sp.GetRequiredService<IAgentGrantAdmin>(),
            sp.GetRequiredService<IAuditLog>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetServices<IGrantDetailWriter>()));
        var app = builder.Build();
        app.MapBazaarCredentialGrantRoutes(GuardAsync);
        return app;
    }

    private static async Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        var auth = await http.RequestServices.GetRequiredService<IConnectionAuthenticator>()
            .AuthenticateAsync(token is null ? null : new HelloCredential(token), new DeviceInfo("http", "http", string.Empty), http.RequestAborted);
        return auth.Ok && auth.Principal is not null ? await run(http, auth.Principal) : Results.StatusCode(StatusCodes.Status401Unauthorized);
    }

    private static GrantRequestDto Dto(string kind = "appkey", string[]? repos = null, Dictionary<string, string>? permissions = null, string agent = "charles") =>
        new(agent, "github", kind, 42, repos ?? ["bazaar"], permissions ?? new Dictionary<string, string> { ["contents"] = "write" });

    private static string Json<T>(T value) => JsonSerializer.Serialize(value);

    private Task<HttpResponseMessage> PostAsync(string path, object body, string token = "owner") =>
        _client.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, path)
            {
                Headers = { { "Authorization", "Bearer " + token } },
                Content = JsonContent.Create(body),
            },
            Ct);

    private async Task<Guid> FileAsync(GrantRequestDto? dto = null)
    {
        var response = await PostAsync(GrantRouteNames.Request, dto ?? Dto());
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return doc.RootElement.GetProperty("approvalId").GetGuid();
    }

    private async Task<ApprovalService.DecisionResult> DecideAsync(Guid id, ApprovalDecision decision = ApprovalDecision.Approve, bool bad = false)
    {
        var row = (await _store.GetAsync(id, Ct))!;
        var signature = _key.SignData(ApprovalSignature.Message(id, decision, row.ArgsHash, row.ExpiresAt, _deviceId), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        if (bad)
        {
            signature[0] ^= 0xFF;
        }

        return await _approvals.DecideAsync(id, decision, _deviceId, signature, _time.GetUtcNow(), Ct);
    }

    private async Task<Guid> ApprovedAsync(GrantRequestDto? dto = null)
    {
        var id = await FileAsync(dto);
        Assert.Equal(ApprovalService.DecisionOutcome.Recorded, (await DecideAsync(id)).Outcome);
        return id;
    }

    private Task<HttpResponseMessage> ApplyAsync(Guid id, GrantRequestDto? dto = null, string token = "owner") =>
        PostAsync(GrantRouteNames.Apply, new { approvalId = id, grant = dto ?? Dto() }, token);

    [Fact]
    public async Task ValidApprovalWritesTheGrant()
    {
        var id = await ApprovedAsync();

        var response = await ApplyAsync(id);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var written = Assert.Single(_writer.Grants);
        Assert.Equal(("charles", "github", id), (written.Agent, written.Service, written.Approval));
        Assert.Equal(CredentialKind.AppKey, written.Grant.CredentialKind);
        Assert.Equal(42, written.Grant.InstallationId);
        Assert.Equal(["bazaar"], written.Grant.Repositories);
        Assert.Equal(ApprovalStatus.Consumed, (await _store.GetAsync(id, Ct))!.Status);
    }

    [Fact]
    public async Task RequestFilesAPendingApprovalAndWritesNothing()
    {
        var id = await FileAsync();

        var row = (await _store.GetAsync(id, Ct))!;
        Assert.Equal(ApprovalStatus.Pending, row.Status);
        Assert.Equal(GrantRequest.ToolName, row.Tool);
        Assert.Equal("charles", row.AgentId);
        Assert.Empty(_writer.Grants);
    }

    [Fact]
    public async Task PendingApprovalIsRefused()
    {
        var id = await FileAsync();

        var response = await ApplyAsync(id);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_writer.Grants);
    }

    [Fact]
    public async Task DeniedApprovalIsRefused()
    {
        var id = await FileAsync();
        await DecideAsync(id, ApprovalDecision.Deny);

        Assert.Equal(HttpStatusCode.Forbidden, (await ApplyAsync(id)).StatusCode);
        Assert.Empty(_writer.Grants);
    }

    [Theory]
    [InlineData("other-agent", "bazaar", "write", "appkey")]
    [InlineData("charles", "other-repo", "write", "appkey")]
    [InlineData("charles", "bazaar", "admin", "appkey")]
    [InlineData("charles", "bazaar", "write", "oauth")]
    public async Task ChangedArgumentsHashIsRefused(string agent, string repo, string level, string kind)
    {
        var id = await ApprovedAsync();

        var asked = Dto(kind, [repo], new Dictionary<string, string> { ["contents"] = level }, agent);
        var response = await ApplyAsync(id, asked);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_writer.Grants);
        Assert.Equal(ApprovalStatus.Approved, (await _store.GetAsync(id, Ct))!.Status);
    }

    [Fact]
    public async Task ChangedInstallationIsRefused()
    {
        var id = await ApprovedAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await ApplyAsync(id, Dto() with { InstallationId = 43 })).StatusCode);
        Assert.Empty(_writer.Grants);
    }

    [Fact]
    public async Task ExpiredApprovalIsRefused()
    {
        var id = await ApprovedAsync();
        _time.Advance(TimeSpan.FromHours(25));

        var response = await ApplyAsync(id);

        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        Assert.Empty(_writer.Grants);
    }

    [Fact]
    public async Task ReusedApprovalIsRefusedAndBacksOnlyOneGrant()
    {
        var id = await ApprovedAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await ApplyAsync(id)).StatusCode);

        var again = await ApplyAsync(id);

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Single(_writer.Grants);
    }

    [Fact]
    public async Task ConcurrentAppliesWriteExactlyOneGrant()
    {
        var id = await ApprovedAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => ApplyAsync(id)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.NoContent));
        Assert.Single(_writer.Grants);
    }

    [Fact]
    public async Task ApprovalForAnotherToolIsRefused()
    {
        var id = await ApprovedAsync();
        var row = (await _store.GetAsync(id, Ct))!;
        Assert.True(await _store.TryReplaceAsync(id, ApprovalStatus.Approved, row with { Tool = "git.push" }, Ct));

        Assert.Equal(HttpStatusCode.Forbidden, (await ApplyAsync(id)).StatusCode);
        Assert.Empty(_writer.Grants);
    }

    [Fact]
    public async Task UnknownApprovalIsNotFound()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await ApplyAsync(Guid.NewGuid())).StatusCode);
        Assert.Empty(_writer.Grants);
    }

    [Fact]
    public async Task ForgedApprovedRowWithoutSignatureIsRefused()
    {
        var id = await FileAsync();
        var row = (await _store.GetAsync(id, Ct))!;
        Assert.True(await _store.TryReplaceAsync(id, ApprovalStatus.Pending, row with { Status = ApprovalStatus.Approved }, Ct));

        Assert.Equal(HttpStatusCode.Forbidden, (await ApplyAsync(id)).StatusCode);
        Assert.Empty(_writer.Grants);
    }

    [Fact]
    public async Task ApprovedRowWithBadSignatureIsRefused()
    {
        var id = await FileAsync();
        var row = (await _store.GetAsync(id, Ct))!;
        var forged = row with
        {
            Status = ApprovalStatus.Approved,
            DecidedBy = "owner",
            DeviceId = _deviceId,
            DecidedAt = _now,
            Signature = new byte[ApprovalSignature.SignatureLength],
        };
        Assert.True(await _store.TryReplaceAsync(id, ApprovalStatus.Pending, forged, Ct));

        Assert.Equal(HttpStatusCode.Forbidden, (await ApplyAsync(id)).StatusCode);
        Assert.Empty(_writer.Grants);
    }

    [Fact]
    public async Task ApprovalSignedByARevokedOrUnknownDeviceIsRefused()
    {
        var id = await ApprovedAsync();
        _keys.Register(new OwnerDeviceKey("owner", _deviceId, _key.ExportSubjectPublicKeyInfo(), Revoked: true));

        Assert.Equal(HttpStatusCode.Forbidden, (await ApplyAsync(id)).StatusCode);

        var row = (await _store.GetAsync(id, Ct))!;
        Assert.True(await _store.TryReplaceAsync(id, ApprovalStatus.Approved, row with { DeviceId = "unknown-device" }, Ct));
        Assert.Equal(HttpStatusCode.Forbidden, (await ApplyAsync(id)).StatusCode);
        Assert.Empty(_writer.Grants);
    }

    [Fact]
    public async Task DecisionFromAnUnenrolledDeviceNeverApproves()
    {
        var id = await FileAsync();
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var row = (await _store.GetAsync(id, Ct))!;
        var signature = stranger.SignData(ApprovalSignature.Message(id, ApprovalDecision.Approve, row.ArgsHash, row.ExpiresAt, "stranger"), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        var result = await _approvals.DecideAsync(id, ApprovalDecision.Approve, "stranger", signature, _now, Ct);

        Assert.Equal(ApprovalService.DecisionOutcome.InvalidSignature, result.Outcome);
        Assert.Equal(HttpStatusCode.Forbidden, (await ApplyAsync(id)).StatusCode);
        Assert.Empty(_writer.Grants);
    }

    [Theory]
    [InlineData("agent")]
    [InlineData("human")]
    public async Task NonOwnerPrincipalIsForbiddenOnEveryRoute(string principal)
    {
        var id = await ApprovedAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(GrantRouteNames.Request, Dto(), principal)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ApplyAsync(id, token: principal)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(GrantRouteNames.Revoke, new { agentId = "charles", service = "github" }, principal)).StatusCode);
        Assert.Empty(_writer.Grants);
        Assert.Empty(_writer.Revokes);
        Assert.Equal(1, _store.Count);
    }

    [Fact]
    public async Task UnauthenticatedCallerIsRefused()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(GrantRouteNames.Request, Dto(), "nobody")).StatusCode);
        Assert.Equal(0, _store.Count);
    }

    [Fact]
    public async Task OwnerClassKindIsRefusedAtRequestAndFilesNothing()
    {
        var response = await PostAsync(GrantRouteNames.Request, Dto(kind: "owner"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _store.Count);
    }

    [Fact]
    public async Task OwnerClassKindIsRefusedAtApplyEvenWithAnApprovedRow()
    {
        var id = await ApprovedAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await ApplyAsync(id, Dto(kind: "owner"))).StatusCode);
        Assert.Empty(_writer.Grants);
    }

    [Theory]
    [InlineData("numeric", "5")]
    [InlineData("unknown", "nonsense")]
    public async Task UnknownKindIsRefused(string _, string kind)
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(GrantRouteNames.Request, Dto(kind: kind))).StatusCode);
        Assert.Equal(0, _store.Count);
    }

    [Theory]
    [InlineData("org/repo", "write")]
    [InlineData("", "write")]
    [InlineData("bazaar", "root")]
    public async Task BadRepositoriesAndPermissionLevelsAreRefused(string repo, string level)
    {
        var dto = Dto(repos: [repo], permissions: new Dictionary<string, string> { ["contents"] = level });

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(GrantRouteNames.Request, dto)).StatusCode);
        Assert.Equal(0, _store.Count);
    }

    [Fact]
    public async Task MalformedBodyIsRefused()
    {
        var response = await _client.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, GrantRouteNames.Request)
            {
                Headers = { { "Authorization", "Bearer owner" } },
                Content = new StringContent("{not json", System.Text.Encoding.UTF8, "application/json"),
            },
            Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task RevokeNeedsNoApprovalAndIsAudited()
    {
        var response = await PostAsync(GrantRouteNames.Revoke, new { agentId = "charles", service = "github" });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var revoke = Assert.Single(_writer.Revokes);
        Assert.Equal(("charles", "github"), (revoke.Agent, revoke.Service));
        Assert.NotEqual(Guid.Empty, revoke.Id);
        Assert.Equal(0, _store.Count);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal("credential.grant.revoked_by_owner", entry.Kind);
        Assert.Equal($"owner:{_ownerId:D}", entry.OnBehalfOf);
        Assert.Contains("charles", entry.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RevokeOfNothingAnswersNotFoundAndStillAudits()
    {
        _writer.HasActive = false;

        var response = await PostAsync(GrantRouteNames.Revoke, new { agentId = "charles", service = "github" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task MissingSeamsMakeEveryRouteReportDegradedAndWriteNothing()
    {
        await using var app = Build(services => services.AddSingleton<IAgentGrantAdmin>(_writer));
        await app.StartAsync(Ct);
        var client = app.GetTestClient();

        foreach (var path in new[] { GrantRouteNames.Request, GrantRouteNames.Apply, GrantRouteNames.Revoke })
        {
            var response = await client.SendAsync(
                new HttpRequestMessage(HttpMethod.Post, path)
                {
                    Headers = { { "Authorization", "Bearer owner" } },
                    Content = JsonContent.Create(new { approvalId = Guid.NewGuid(), grant = Dto(), agentId = "charles", service = "github" }),
                },
                Ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }

        Assert.Empty(_writer.Grants);
        Assert.Empty(_writer.Revokes);
    }

    [Fact]
    public void ManifestHasDescriptionAndTags()
    {
        var manifest = CredentialBrokerGrantsComponent.ManifestDefinition;
        Assert.False(string.IsNullOrWhiteSpace(manifest.Description));
        Assert.NotEmpty(manifest.Tags ?? []);
    }

    [Fact]
    public void ArgumentsHashIgnoresRepositoryAndPermissionOrder()
    {
        var a = Dto(repos: ["b", "a"], permissions: new Dictionary<string, string> { ["x"] = "read", ["y"] = "write" }).ToRequest()!;
        var b = Dto(repos: ["a", "b", "a"], permissions: new Dictionary<string, string> { ["y"] = "write", ["x"] = "read" }).ToRequest()!;

        Assert.Equal(a.ArgsJson().GetRawText(), b.ArgsJson().GetRawText());
    }

    private static GrantRequestDto WagDto(string tokenEndpoint = "https://as.example/token", string kind = "oauth", string issuer = "https://as.example") =>
        Dto(kind, [], new Dictionary<string, string>()) with
        {
            Service = "as-one",
            Detail = new GrantDetailDto("wag", JsonElement.Parse(
                $$"""{"asIssuer":"{{issuer}}","tokenEndpoint":"{{tokenEndpoint}}","resources":["https://api.example/"],"scopes":["read"],"includeNickname":false,"includeRoles":false}""")),
        };

    [Fact]
    public async Task ApprovedGrantWithDetailWritesTheBaseGrantThenTheDetail()
    {
        var dto = WagDto();
        var id = await ApprovedAsync(dto);

        var response = await ApplyAsync(id, dto);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var saved = Assert.Single(_detailWriter.Saved);
        Assert.Equal(_writer.LastGrantId, saved.GrantId);
        Assert.Contains("https://as.example/token", saved.Body);
        Assert.Empty(_writer.Revokes);
    }

    [Fact]
    public async Task ApprovalForOneDetailCannotWriteAnother()
    {
        var id = await ApprovedAsync(WagDto());

        var response = await ApplyAsync(id, WagDto(tokenEndpoint: "https://evil.example/token"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_writer.Grants);
        Assert.Empty(_detailWriter.Saved);
        Assert.Equal(ApprovalStatus.Approved, (await _store.GetAsync(id, Ct))!.Status);
    }

    [Fact]
    public async Task ApprovalForNoDetailCannotCarryADetail()
    {
        var plain = WagDto() with { Detail = null };
        var id = await ApprovedAsync(plain);

        var response = await ApplyAsync(id, WagDto());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_writer.Grants);
    }

    [Fact]
    public async Task ApprovalForADetailCannotBeAppliedWithoutIt()
    {
        var id = await ApprovedAsync(WagDto());

        var response = await ApplyAsync(id, WagDto() with { Detail = null });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_writer.Grants);
    }

    [Fact]
    public async Task DetailMemberOrderDoesNotChangeTheHash()
    {
        var id = await ApprovedAsync(WagDto());
        var reordered = WagDto() with
        {
            Detail = new GrantDetailDto("wag", JsonElement.Parse(
                """{"scopes":["read"],"resources":["https://api.example/"],"tokenEndpoint":"https://as.example/token","includeRoles":false,"includeNickname":false,"asIssuer":"https://as.example"}""")),
        };

        Assert.Equal(HttpStatusCode.NoContent, (await ApplyAsync(id, reordered)).StatusCode);
    }

    [Fact]
    public async Task FailedDetailWriteRetiresTheBaseGrantAndAnswersWriteFailed()
    {
        var dto = WagDto();
        var id = await ApprovedAsync(dto);
        _detailWriter.Fail = true;

        var response = await ApplyAsync(id, dto);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("grant_write_failed", await response.Content.ReadAsStringAsync(Ct));
        Assert.Single(_writer.Grants);
        var revoke = Assert.Single(_writer.Revokes);
        Assert.Equal(("charles", "as-one"), (revoke.Agent, revoke.Service));
        Assert.Contains(_audit.Entries, e => e.Kind == GrantApprovalService.DetailFailedKind && e.Payload.Contains("\"base_grant_retired\":true", StringComparison.Ordinal));
        Assert.Equal(ApprovalStatus.Consumed, (await _store.GetAsync(id, Ct))!.Status);
    }

    [Fact]
    public async Task DetailTheWriterRejectsIsInvalidAndFilesNothing()
    {
        var response = await PostAsync(GrantRouteNames.Request, WagDto(kind: "appkey"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("invalid_grant", await response.Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [InlineData("{\"kind\":\"wag\"}")]
    [InlineData("{\"kind\":\"wag\",\"body\":[]}")]
    [InlineData("{\"body\":{}}")]
    public async Task MalformedDetailIsABadRequest(string detailJson)
    {
        var body = $$"""{"agentId":"charles","service":"as-one","credentialKind":"oauth","installationId":1,"repositories":[],"permissions":{},"detail":{{detailJson}}}""";
        var response = await _client.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, GrantRouteNames.Request)
            {
                Headers = { { "Authorization", "Bearer owner" } },
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            },
            Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task WithNoDetailModuleAWagDetailIsRefusedWithATypedReasonAndPlainGrantsStillWork()
    {
        await using var app = BuildWithoutDetailModule();
        await app.StartAsync(Ct);
        var client = app.GetTestClient();

        async Task<HttpResponseMessage> Post(string path, object body) => await client.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, path) { Headers = { { "Authorization", "Bearer owner" } }, Content = JsonContent.Create(body) }, Ct);

        var refused = await Post(GrantRouteNames.Request, WagDto());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("detail_unsupported", await refused.Content.ReadAsStringAsync(Ct));
        Assert.Empty(await _store.ListPendingAsync(_time.GetUtcNow(), 10, Ct));

        Assert.Equal(HttpStatusCode.Accepted, (await Post(GrantRouteNames.Request, Dto())).StatusCode);
    }

    [Fact]
    public async Task ApplyWithNoDetailModuleRefusesADetailAndConsumesNothing()
    {
        var dto = WagDto();
        var id = await ApprovedAsync(dto);
        await using var app = BuildWithoutDetailModule();
        await app.StartAsync(Ct);

        var response = await app.GetTestClient().SendAsync(
            new HttpRequestMessage(HttpMethod.Post, GrantRouteNames.Apply)
            {
                Headers = { { "Authorization", "Bearer owner" } },
                Content = JsonContent.Create(new { approvalId = id, grant = dto }),
            },
            Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Empty(_writer.Grants);
        Assert.Equal(ApprovalStatus.Approved, (await _store.GetAsync(id, Ct))!.Status);
    }

    private WebApplication BuildWithoutDetailModule() => Build(services =>
    {
        services.AddSingleton<IApprovalStore>(_store);
        services.AddSingleton(_approvals);
        services.AddSingleton<IOwnerKeyRegistry>(_keys);
        services.AddSingleton<IAgentGrantAdmin>(_writer);
        services.AddSingleton<IAuditLog>(_audit);
    });
}
