using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bazaar.Approvals;
using Bazaar.Server.Biometric;
using Bazaar.Server.Components.Backup.Recovery;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.OwnerRecovery.Http.Tests;

/// <summary>The recovery routes (doc 48 sections 7 and 7a) with in-memory stores, a software hardware key and fake alert, enrolment and approval ports.</summary>
public sealed partial class OwnerRecoveryRouteTests
{
    private static readonly Guid _owner = Guid.Parse("0197a000-0000-7000-8000-000000000001");
    private static readonly Guid _device = Guid.Parse("0197a000-0000-7000-8000-0000000000d1");
    private static readonly DateTimeOffset _now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Rig : IAsyncDisposable
    {
        public MemoryCaseStore Cases { get; } = new();
        public MemoryMemberStore Members { get; } = new();
        public FakeAlertSink Alerts { get; } = new();
        public FakeEnrolment Enrolment { get; } = new();
        public FakeRevoker Revoker { get; } = new();
        public FakeAuth Auth { get; } = new();
        public FakeTimeProvider Time { get; } = new(_now);
        public FakeOwnerSignature Signature { get; }
        public FakeBiometric Biometric { get; }
        public OwnerRecoveryHttpOptions Options { get; } = new() { RelyingPartyId = SoftKey.RelyingParty, AllowedOrigins = [SoftKey.Origin] };
        public IQuorumSettingsSource? Source { get; set; }
        public bool WithVerifiers { get; set; } = true;
        public CapturedLogs Logs { get; } = new();
        public SoftKey[] Keys { get; } = [new SoftKey(1), new SoftKey(2), new SoftKey(3)];
        public HttpClient Client { get; private set; } = null!;
        private WebApplication? _app;
        private readonly bool _configured;

        public Rig(bool configured = true, OwnerSignatureVerdict signature = OwnerSignatureVerdict.Valid, BiometricVerdict biometric = BiometricVerdict.Valid)
        {
            _configured = configured;
            Signature = new FakeOwnerSignature(signature);
            Biometric = new FakeBiometric(biometric);
            for (var i = 0; i < Keys.Length; i++)
            {
                Members.AddCredentialAsync("bo" + (i + 1), Keys[i].Credential, Ct).GetAwaiter().GetResult();
            }

            Auth.Tokens["owner"] = AuthResult.Success(new PrincipalRef(_owner, "owner"), _device.ToString("D"));
            Auth.Tokens["coworker"] = AuthResult.Success(new PrincipalRef(_owner, "human"), _device.ToString("D"));
        }

        public async Task StartAsync()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Logging.SetMinimumLevel(LogLevel.Trace);
            builder.Logging.AddProvider(Logs);
            builder.Services.AddRouting();
            builder.Services.AddOptions<WireOptions>();
            builder.Services.AddSingleton<TimeProvider>(Time);
            builder.Services.AddSingleton<IConnectionAuthenticator>(Auth);
            if (_configured)
            {
                builder.Services.AddSingleton<IRecoveryCaseStore>(Cases);
                builder.Services.AddSingleton<IRecoveryMemberStore>(Members);
                if (Source is not null)
                {
                    builder.Services.AddSingleton(Source);
                }

                builder.Services.AddSingleton(new OwnerRecoveryCoordinator(new NoDelivery(), Alerts, Enrolment, Revoker));
                builder.Services.AddSingleton<Bazaar.Server.DeviceEnrolment.IEnrolOwnerDirectory>(new FakeOwnerDirectory(_owner));
                if (WithVerifiers)
                {
                    builder.Services.AddSingleton<IOwnerSignatureVerifier>(Signature);
                    builder.Services.AddSingleton<IBiometricAssertionVerifier>(Biometric);
                }

                builder.Services.AddSingleton(Options);
                builder.Services.AddSingleton(new Fido2Options(SoftKey.RelyingParty, [SoftKey.Origin]));
                builder.Services.AddSingleton(sp => new RecoveryRateLimiter(Options, Time));
                builder.Services.AddSingleton(sp => new PendingChallenges(Options, Time));
            }

            _app = builder.Build();
            _app.Use(async (ctx, next) =>
            {
                if (ctx.Request.Headers.TryGetValue("X-Test-Ip", out var ip))
                {
                    ctx.Connection.RemoteIpAddress = IPAddress.Parse(ip.ToString());
                }

                await next();
            });
            _app.MapBazaarOwnerRecoveryRoutes();
            await _app.StartAsync(Ct);
            Client = _app.GetTestClient();
        }

        public async ValueTask DisposeAsync()
        {
            if (_app is not null)
            {
                await _app.DisposeAsync();
            }
        }

        public async Task<HttpResponseMessage> PostAsync(string path, object? body, string? token = null, string? ip = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path);
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            if (ip is not null)
            {
                request.Headers.Add("X-Test-Ip", ip);
            }

            if (body is not null)
            {
                request.Content = body is string raw
                    ? new StringContent(raw, Encoding.UTF8, "application/json")
                    : JsonContent.Create(body, options: new JsonSerializerOptions(JsonSerializerDefaults.Web));
            }

            return await Client.SendAsync(request, Ct);
        }

        public async Task<HttpResponseMessage> GetCaseAsync(string? token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, OwnerRecoveryRoutes.Case);
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            return await Client.SendAsync(request, Ct);
        }

        public async Task<OwnerRecoveryChallengeReplyDto> ChallengeAsync(string member)
        {
            var reply = await PostAsync(OwnerRecoveryRoutes.Challenge, new { memberId = member });
            Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
            return (await reply.Content.ReadFromJsonAsync(OwnerRecoveryJsonContext.Default.OwnerRecoveryChallengeReplyDto, Ct))!;
        }

        /// <summary>Asks for the challenge, signs it with the member's key and posts it to <paramref name="route"/>.</summary>
        public async Task<HttpResponseMessage> SignedAsync(string route, int member)
        {
            var challenge = await ChallengeAsync("bo" + member);
            return await PostAsync(route, new { memberId = "bo" + member, assertion = Keys[member - 1].Sign(challenge.Challenge) });
        }

        public async Task<string> InitiateAsync(int member = 1)
        {
            var reply = await SignedAsync(OwnerRecoveryRoutes.Initiate, member);
            Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
            return (await Body(reply)).CaseId!;
        }

        public async Task<HttpResponseMessage> CompleteAsync(string caseId, int member)
        {
            var challenge = await ChallengeAsync("bo" + member);
            return await PostAsync(OwnerRecoveryRoutes.Complete, new { caseId, memberId = "bo" + member, assertion = Keys[member - 1].Sign(challenge.Challenge) });
        }

        public static object CancelBody(string caseId) => new
        {
            caseId,
            approvalId = Guid.NewGuid(),
            nonce = Convert.ToBase64String(new byte[16]),
            issuedAt = _now,
            expiresAt = _now.AddMinutes(2),
            signature = Convert.ToBase64String([1, 2, 3]),
            biometric = new { version = 1, credentialId = Convert.ToBase64String([1]), authenticatorData = Convert.ToBase64String([2]), clientDataJson = Convert.ToBase64String([3]), signature = Convert.ToBase64String([4]) },
        };
    }

    private sealed class NoDelivery : IShareDeliverySink
    {
        public Task DeliverAsync(string backupOwnerId, ReadOnlyMemory<byte> envelope, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static async Task<OwnerRecoveryReplyDto> Body(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync(OwnerRecoveryJsonContext.Default.OwnerRecoveryReplyDto, Ct))!;

    private static async Task<Rig> StartedAsync(Rig rig)
    {
        await rig.StartAsync();
        return rig;
    }

    [Fact]
    public async Task Unconfigured_routes_answer_503()
    {
        await using var rig = await StartedAsync(new Rig(configured: false));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await rig.PostAsync(OwnerRecoveryRoutes.Challenge, new { memberId = "bo1" })).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await rig.PostAsync(OwnerRecoveryRoutes.Initiate, new { memberId = "bo1", assertion = "AA==" })).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await rig.PostAsync(OwnerRecoveryRoutes.Cancel, new { caseId = "x" }, "owner")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await rig.GetCaseAsync("owner")).StatusCode);
    }

    [Fact]
    public async Task Plain_http_from_a_non_loopback_address_is_refused()
    {
        await using var rig = await StartedAsync(new Rig());
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.PostAsync(OwnerRecoveryRoutes.Challenge, new { memberId = "bo1" }, ip: "203.0.113.9")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.PostAsync(OwnerRecoveryRoutes.Challenge, new { memberId = "bo1" }, ip: "203.0.113.9")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await rig.PostAsync(OwnerRecoveryRoutes.Challenge, new { memberId = "bo1" }, ip: "127.0.0.1")).StatusCode);
    }

    [Fact]
    public async Task Owner_routes_refuse_a_missing_token_and_a_non_owner()
    {
        await using var rig = await StartedAsync(new Rig());
        var caseId = await rig.InitiateAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.GetCaseAsync(null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.GetCaseAsync("bogus")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.GetCaseAsync("coworker")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.PostAsync(OwnerRecoveryRoutes.Cancel, Rig.CancelBody(caseId), "coworker")).StatusCode);
        Assert.Equal(1, rig.Cases.OpenCount());
        Assert.Equal(0, rig.Biometric.Calls);
    }

    [Fact]
    public async Task Owner_reads_the_open_case_without_a_nonce()
    {
        await using var rig = await StartedAsync(new Rig());
        var caseId = await rig.InitiateAsync();
        var reply = await rig.GetCaseAsync("owner");
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        var text = await reply.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("nonce", text, StringComparison.OrdinalIgnoreCase);
        var dto = JsonSerializer.Deserialize(text, OwnerRecoveryJsonContext.Default.OwnerRecoveryCaseDto)!;
        Assert.Equal(caseId, dto.CaseId);
        Assert.Equal("Waiting", dto.State);
        Assert.Equal(0, dto.AcceptedCount);
        Assert.Equal(2, dto.Threshold);
        Assert.Equal(_now + TimeSpan.FromHours(72), dto.LockEndsAt);
    }

    [Fact]
    public async Task No_open_case_reads_as_404()
    {
        await using var rig = await StartedAsync(new Rig());
        Assert.Equal(HttpStatusCode.NotFound, (await rig.GetCaseAsync("owner")).StatusCode);
    }

    [Fact]
    public async Task Threshold_assertions_and_an_elapsed_lock_complete_once_with_a_code()
    {
        await using var rig = await StartedAsync(new Rig());
        var caseId = await rig.InitiateAsync();
        Assert.Equal(1, rig.Alerts.Sent);

        Assert.Equal(1, (await Body(await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 1))).AcceptedCount);
        Assert.Equal(2, (await Body(await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 2))).AcceptedCount);

        // Still inside the lock.
        var early = await rig.CompleteAsync(caseId, 1);
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("time_lock_running", (await Body(early)).Reason);
        Assert.Equal(0, rig.Enrolment.Issued);

        rig.Time.Advance(TimeSpan.FromHours(72));
        var done = await rig.CompleteAsync(caseId, 2);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        var dto = (await done.Content.ReadFromJsonAsync(OwnerRecoveryJsonContext.Default.OwnerRecoveryCompleteReplyDto, Ct))!;
        Assert.True(dto.Ok);
        Assert.Equal("CODE-ABC-123", dto.EnrolmentCode);
        Assert.Equal(1, rig.Revoker.Calls);
        Assert.Equal(RecoveryState.Completed, rig.Cases.Find(caseId)!.State);

        // The case is closed: a second request gets no code.
        var again = await rig.CompleteAsync(caseId, 2);
        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
        Assert.Equal(1, rig.Enrolment.Issued);
        Assert.DoesNotContain("CODE-ABC", await again.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_assertion_short_of_the_threshold_is_refused()
    {
        await using var rig = await StartedAsync(new Rig());
        var caseId = await rig.InitiateAsync();
        await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 1);
        rig.Time.Advance(TimeSpan.FromHours(73));

        var reply = await rig.CompleteAsync(caseId, 1);
        Assert.Equal(HttpStatusCode.Conflict, reply.StatusCode);
        Assert.Equal("threshold_not_met", (await Body(reply)).Reason);
        Assert.Equal(0, rig.Enrolment.Issued);
        Assert.Equal(0, rig.Revoker.Calls);
    }

    [Fact]
    public async Task A_member_asserting_twice_counts_once()
    {
        await using var rig = await StartedAsync(new Rig());
        var caseId = await rig.InitiateAsync();
        Assert.Equal(1, (await Body(await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 1))).AcceptedCount);
        Assert.Equal(1, (await Body(await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 1))).AcceptedCount);
        rig.Time.Advance(TimeSpan.FromHours(73));

        var reply = await rig.CompleteAsync(caseId, 1);
        Assert.Equal(HttpStatusCode.Conflict, reply.StatusCode);
        Assert.Equal("threshold_not_met", (await Body(reply)).Reason);
    }

    [Fact]
    public async Task A_member_who_did_not_take_part_cannot_complete()
    {
        await using var rig = await StartedAsync(new Rig());
        var caseId = await rig.InitiateAsync();
        await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 1);
        await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 2);
        rig.Time.Advance(TimeSpan.FromHours(73));
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.CompleteAsync(caseId, 3)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.CompleteAsync("0000", 1)).StatusCode);
        Assert.Equal(0, rig.Enrolment.Issued);
    }

    [Fact]
    public async Task Owner_cancel_during_the_lock_stops_completion()
    {
        await using var rig = await StartedAsync(new Rig());
        var caseId = await rig.InitiateAsync();
        await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 1);
        await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 2);

        var cancel = await rig.PostAsync(OwnerRecoveryRoutes.Cancel, Rig.CancelBody(caseId), "owner");
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal(RecoveryState.Cancelled, rig.Cases.Find(caseId)!.State);

        // The approval was checked against the token's human and device, the case-bound args hash and the biometric verifier (high risk).
        var payload = Assert.Single(rig.Signature.Seen);
        Assert.Equal(OwnerRecoveryCancel.Action, payload.Action);
        Assert.Equal(_owner, payload.HumanId);
        Assert.Equal(_device.ToString("D"), payload.DeviceId);
        Assert.Equal(OwnerRecoveryCancel.ArgsHash(caseId), payload.ArgsHash);
        Assert.Equal(1, rig.Biometric.Calls);
        Assert.True(rig.Biometric.HighRisk);

        rig.Time.Advance(TimeSpan.FromHours(73));
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.CompleteAsync(caseId, 1)).StatusCode);
        Assert.Equal(0, rig.Enrolment.Issued);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.GetCaseAsync("owner")).StatusCode);
    }

    [Fact]
    public async Task Cancel_without_a_valid_biometric_leaves_the_case_open()
    {
        await using var rig = await StartedAsync(new Rig(biometric: BiometricVerdict.ChallengeMismatch));
        var caseId = await rig.InitiateAsync();
        var reply = await rig.PostAsync(OwnerRecoveryRoutes.Cancel, Rig.CancelBody(caseId), "owner");
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal("biometric_refused", (await Body(reply)).Reason);
        Assert.Equal(RecoveryState.Waiting, rig.Cases.Find(caseId)!.State);
    }

    [Fact]
    public async Task Cancel_without_a_valid_owner_signature_leaves_the_case_open()
    {
        await using var rig = await StartedAsync(new Rig(signature: OwnerSignatureVerdict.BadSignature));
        var caseId = await rig.InitiateAsync();
        var reply = await rig.PostAsync(OwnerRecoveryRoutes.Cancel, Rig.CancelBody(caseId), "owner");
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal(0, rig.Biometric.Calls);
        Assert.Equal(RecoveryState.Waiting, rig.Cases.Find(caseId)!.State);
    }

    [Fact]
    public async Task Cancel_naming_another_case_is_404()
    {
        await using var rig = await StartedAsync(new Rig());
        await rig.InitiateAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await rig.PostAsync(OwnerRecoveryRoutes.Cancel, Rig.CancelBody("other-case"), "owner")).StatusCode);
        Assert.Equal(0, rig.Biometric.Calls);
    }

    [Fact]
    public async Task A_second_initiate_while_a_case_is_open_is_409()
    {
        await using var rig = await StartedAsync(new Rig());
        await rig.InitiateAsync(1);
        var second = await rig.SignedAsync(OwnerRecoveryRoutes.Initiate, 2);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(1, rig.Cases.OpenCount());
        Assert.Equal(1, rig.Alerts.Sent);
    }

    [Fact]
    public async Task A_refused_alert_leaves_no_open_case()
    {
        await using var rig = await StartedAsync(new Rig());
        rig.Alerts.Refuse = true;
        var reply = await rig.SignedAsync(OwnerRecoveryRoutes.Initiate, 1);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, reply.StatusCode);
        Assert.Equal("alert_failed", (await Body(reply)).Reason);
        Assert.Equal(0, rig.Cases.OpenCount());
        Assert.Equal(HttpStatusCode.NotFound, (await rig.GetCaseAsync("owner")).StatusCode);

        // With the alert path back, a fresh initiate works.
        rig.Alerts.Refuse = false;
        await rig.InitiateAsync(2);
        Assert.Equal(1, rig.Cases.OpenCount());
    }

    [Fact]
    public async Task A_replayed_assertion_is_refused()
    {
        await using var rig = await StartedAsync(new Rig());
        await rig.InitiateAsync();
        var challenge = await rig.ChallengeAsync("bo2");
        var assertion = rig.Keys[1].Sign(challenge.Challenge);
        Assert.Equal(HttpStatusCode.OK, (await rig.PostAsync(OwnerRecoveryRoutes.Assert, new { memberId = "bo2", assertion })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.PostAsync(OwnerRecoveryRoutes.Assert, new { memberId = "bo2", assertion })).StatusCode);
    }

    [Fact]
    public async Task An_assertion_without_user_verification_or_for_another_member_is_refused()
    {
        await using var rig = await StartedAsync(new Rig());
        await rig.InitiateAsync();
        var challenge = await rig.ChallengeAsync("bo2");
        var noUv = rig.Keys[1].Sign(challenge.Challenge, userVerified: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.PostAsync(OwnerRecoveryRoutes.Assert, new { memberId = "bo2", assertion = noUv })).StatusCode);
        var wrongMember = rig.Keys[2].Sign(challenge.Challenge);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.PostAsync(OwnerRecoveryRoutes.Assert, new { memberId = "bo2", assertion = wrongMember })).StatusCode);
    }

    [Fact]
    public async Task Initiate_without_a_challenge_or_by_an_unknown_member_is_refused()
    {
        await using var rig = await StartedAsync(new Rig());
        var key = new SoftKey(9);
        var stranger = await rig.PostAsync(OwnerRecoveryRoutes.Challenge, new { memberId = "stranger" });
        var known = await rig.PostAsync(OwnerRecoveryRoutes.Challenge, new { memberId = "bo1" });
        var strangerBody = await stranger.Content.ReadAsStringAsync(Ct);
        var knownBody = await known.Content.ReadAsStringAsync(Ct);

        // Same status and same set of members in the reply, so the answer does not say who is registered.
        Assert.Equal(known.StatusCode, stranger.StatusCode);
        Assert.Equal(
            JsonElement.Parse(knownBody).EnumerateObject().Select(p => p.Name).Order(),
            JsonElement.Parse(strangerBody).EnumerateObject().Select(p => p.Name).Order());

        var dto = JsonSerializer.Deserialize(strangerBody, OwnerRecoveryJsonContext.Default.OwnerRecoveryChallengeReplyDto)!;
        var reply = await rig.PostAsync(OwnerRecoveryRoutes.Initiate, new { memberId = "stranger", assertion = key.Sign(dto.Challenge) });
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);

        // A registered member who never asked for a challenge cannot start a case either.
        var noChallenge = rig.Keys[0].Sign(Convert.ToBase64String(new byte[32]));
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.PostAsync(OwnerRecoveryRoutes.Initiate, new { memberId = "bo3", assertion = noChallenge })).StatusCode);
        Assert.Equal(0, rig.Cases.OpenCount());
    }

    [Fact]
    public async Task Bad_and_oversized_bodies_are_400_and_413()
    {
        await using var rig = await StartedAsync(new Rig());
        foreach (var route in new[] { OwnerRecoveryRoutes.Challenge, OwnerRecoveryRoutes.Initiate, OwnerRecoveryRoutes.Assert, OwnerRecoveryRoutes.Complete })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await rig.PostAsync(route, "{not json")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await rig.PostAsync(route, "null")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await rig.PostAsync(route, "{\"memberId\":\"bad id!\",\"assertion\":\"AA==\"}")).StatusCode);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await rig.PostAsync(route, "{\"memberId\":\"" + new string('a', 40_000) + "\"}")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await rig.PostAsync(OwnerRecoveryRoutes.Assert, new { memberId = "bo1", assertion = "***" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.PostAsync(OwnerRecoveryRoutes.Cancel, "{not json", "owner")).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await rig.PostAsync(OwnerRecoveryRoutes.Cancel, "{\"caseId\":\"" + new string('a', 40_000) + "\"}", "owner")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.PostAsync(OwnerRecoveryRoutes.Cancel, new { caseId = "x", nonce = "AA==" }, "owner")).StatusCode);
    }

    [Fact]
    public async Task Unauthenticated_routes_are_rate_limited_per_address_and_per_member()
    {
        await using var rig = await StartedAsync(new Rig());
        rig.Options.MaxRequestsPerMinutePerIp = 3;
        rig.Options.MaxRequestsPerMinutePerMember = 100;
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await rig.PostAsync(OwnerRecoveryRoutes.Challenge, new { memberId = "bo1" }, ip: "127.0.0.1")).StatusCode);
        }

        var limited = await rig.PostAsync(OwnerRecoveryRoutes.Challenge, new { memberId = "bo1" }, ip: "127.0.0.1");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);

        // Another address is not affected; the window resets with time.
        Assert.Equal(HttpStatusCode.OK, (await rig.PostAsync(OwnerRecoveryRoutes.Challenge, new { memberId = "bo1" }, ip: "127.0.0.2")).StatusCode);
        rig.Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.OK, (await rig.PostAsync(OwnerRecoveryRoutes.Challenge, new { memberId = "bo1" }, ip: "127.0.0.1")).StatusCode);

        rig.Options.MaxRequestsPerMinutePerIp = 100;
        rig.Options.MaxRequestsPerMinutePerMember = 2;
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            statuses.Add((await rig.PostAsync(OwnerRecoveryRoutes.Challenge, new { memberId = "bo2" }, ip: "127.0.0.3")).StatusCode);
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests], statuses);
        Assert.Equal(HttpStatusCode.OK, (await rig.PostAsync(OwnerRecoveryRoutes.Challenge, new { memberId = "bo3" }, ip: "127.0.0.3")).StatusCode);
    }
}
