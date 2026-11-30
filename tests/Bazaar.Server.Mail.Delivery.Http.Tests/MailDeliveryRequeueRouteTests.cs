using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Bazaar.Server.Identity;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Mail.Delivery.Http.Tests;

public sealed class MailDeliveryRequeueRouteTests
{
    private static readonly Guid _exhausted = Guid.Parse("00000000-0000-0000-0000-00000000e001");
    private static readonly Guid _underCap = Guid.Parse("00000000-0000-0000-0000-00000000e002");
    private static readonly Guid _failed = Guid.Parse("00000000-0000-0000-0000-00000000f001");
    private static readonly Guid _sent = Guid.Parse("00000000-0000-0000-0000-00000000f002");
    private static readonly Guid _unknown = Guid.Parse("00000000-0000-0000-0000-00000000dead");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // States: exhausted held, held under the cap, failed outbound, sent outbound. The store holds metadata only, like the real one.
    private sealed class FakeStore : IMailRequeueStore
    {
        public HashSet<Guid> HeldExhausted { get; } = [_exhausted];

        public HashSet<Guid> HeldOther { get; } = [_underCap];

        public HashSet<Guid> Failed { get; } = [_failed];

        public HashSet<Guid> Other { get; } = [_sent];

        public List<Guid> Requeued { get; } = [];

        public bool Throws { get; set; }

        private void Check()
        {
            if (Throws)
            {
                throw new InvalidOperationException("secret@leak.example password");
            }
        }

        public Task<IReadOnlyList<ExhaustedHeldMail>> ListExhaustedHeldAsync(int maxAttempts, int limit, CancellationToken ct)
        {
            Check();
            return Task.FromResult<IReadOnlyList<ExhaustedHeldMail>>(
                [.. HeldExhausted.Select(id => new ExhaustedHeldMail(id, new MailboxRef("bazaar.test", "ada"), new DateTimeOffset(2026, 11, 29, 8, 0, 0, TimeSpan.Zero), maxAttempts, new DateTimeOffset(2026, 11, 29, 9, 0, 0, TimeSpan.Zero)))]);
        }

        public Task<RequeueOutcome> RequeueHeldAsync(Guid messageId, int maxAttempts, CancellationToken ct)
        {
            Check();
            if (HeldExhausted.Remove(messageId))
            {
                Requeued.Add(messageId);
                return Task.FromResult(RequeueOutcome.Requeued);
            }

            return Task.FromResult(HeldOther.Contains(messageId) ? RequeueOutcome.NotEligible : RequeueOutcome.NotFound);
        }

        public Task<IReadOnlyList<FailedOutboundMail>> ListFailedOutboundAsync(int limit, CancellationToken ct)
        {
            Check();
            return Task.FromResult<IReadOnlyList<FailedOutboundMail>>(
                [.. Failed.Select(id => new FailedOutboundMail(id, new MailboxRef("bazaar.test", "ada"), new DateTimeOffset(2026, 11, 29, 8, 0, 0, TimeSpan.Zero), 8, "attempts_exhausted", null))]);
        }

        public Task<RequeueOutcome> RequeueOutboundAsync(Guid messageId, DateTimeOffset now, CancellationToken ct)
        {
            Check();
            if (Failed.Remove(messageId))
            {
                Requeued.Add(messageId);
                return Task.FromResult(RequeueOutcome.Requeued);
            }

            return Task.FromResult(Other.Contains(messageId) ? RequeueOutcome.NotEligible : RequeueOutcome.NotFound);
        }
    }

    private sealed class RecordingAudit : IIdentityAudit
    {
        public List<(string Kind, string Payload)> Rows { get; } = [];

        public bool Fails { get; set; }

        public Task AppendAsync(string kind, string payloadJson, CancellationToken ct)
        {
            if (Fails)
            {
                return Task.FromException(new InvalidOperationException("audit down"));
            }

            lock (Rows)
            {
                Rows.Add((kind, payloadJson));
            }

            return Task.CompletedTask;
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly WebApplication _app;

        public Fixture(bool withStore = true, bool withAudit = true)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddRouting();
            if (withStore)
            {
                builder.Services.AddSingleton<IMailRequeueStore>(Store);
            }

            if (withAudit)
            {
                builder.Services.AddSingleton<IIdentityAudit>(Audit);
            }

            _app = builder.Build();
            _app.MapBazaarMailDeliveryRequeueRoutes(GuardAsync);
            _app.StartAsync(Ct).GetAwaiter().GetResult();
            Client = _app.GetTestClient();
        }

        public FakeStore Store { get; } = new();

        public RecordingAudit Audit { get; } = new();

        public HttpClient Client { get; }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
        }

        public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? bearer)
        {
            var request = new HttpRequestMessage(method, path);
            if (bearer is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            }

            return Client.SendAsync(request, Ct);
        }
    }

    // Stands in for HttpCallerGuard.Guarded: the bearer is the principal kind; none or unknown is 401, "limited" is the rate bucket's 429.
    private static Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        return token switch
        {
            "owner" or "human" or "agent" => run(http, new PrincipalRef(Guid.Parse("11111111-1111-1111-1111-111111111111"), token)),
            "limited" => Task.FromResult(Results.StatusCode(StatusCodes.Status429TooManyRequests)),
            _ => Task.FromResult(Results.StatusCode(StatusCodes.Status401Unauthorized)),
        };
    }

    private static string HeldRequeue(Guid id) => "/mail/delivery/held/" + id + "/requeue";

    private static string OutboundRequeue(Guid id) => "/mail/delivery/outbound/" + id + "/requeue";

    [Fact]
    public async Task The_owner_lists_exhausted_held_mail_and_failed_outbound_as_metadata_only()
    {
        await using var f = new Fixture();

        using var held = await f.SendAsync(HttpMethod.Get, MailDeliveryRequeueRoutes.HeldPath, "owner");
        using var failed = await f.SendAsync(HttpMethod.Get, MailDeliveryRequeueRoutes.FailedPath, "owner");

        Assert.Equal(HttpStatusCode.OK, held.StatusCode);
        Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
        Assert.Contains("no-store", held.Headers.CacheControl?.ToString());
        var heldText = await held.Content.ReadAsStringAsync(Ct);
        var failedText = await failed.Content.ReadAsStringAsync(Ct);
        using var heldDoc = JsonDocument.Parse(heldText);
        var row = heldDoc.RootElement[0];
        Assert.Equal(["mailId", "mailbox", "receivedAt", "attempts", "lastAttemptAt"], row.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(_exhausted, row.GetProperty("mailId").GetGuid());
        using var failedDoc = JsonDocument.Parse(failedText);
        Assert.Equal(["id", "mailbox", "createdAt", "attempts", "lastError", "nextAttemptAt"], failedDoc.RootElement[0].EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("attempts_exhausted", failedDoc.RootElement[0].GetProperty("lastError").GetString());
        foreach (var text in new[] { heldText, failedText })
        {
            Assert.DoesNotContain("subject", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("body", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("recipient", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task The_owner_requeues_an_exhausted_held_row_and_a_failed_outbound_row_and_each_is_audited_without_content()
    {
        await using var f = new Fixture();

        using var held = await f.SendAsync(HttpMethod.Post, HeldRequeue(_exhausted), "owner");
        using var outbound = await f.SendAsync(HttpMethod.Post, OutboundRequeue(_failed), "owner");

        Assert.Equal(HttpStatusCode.NoContent, held.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, outbound.StatusCode);
        Assert.Equal([_exhausted, _failed], f.Store.Requeued);
        Assert.Equal([MailDeliveryRequeueRoutes.HeldAuditKind, MailDeliveryRequeueRoutes.OutboundAuditKind], f.Audit.Rows.Select(r => r.Kind).ToArray());
        foreach (var (_, payload) in f.Audit.Rows)
        {
            using var doc = JsonDocument.Parse(payload);
            Assert.Equal(["message_id", "by"], doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.DoesNotContain("@", payload, StringComparison.Ordinal);
            Assert.DoesNotContain("bazaar.test", payload, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("human")]
    [InlineData("agent")]
    public async Task A_non_owner_principal_is_denied_on_every_route_and_nothing_changes(string kind)
    {
        await using var f = new Fixture();

        var statuses = new[]
        {
            (await f.SendAsync(HttpMethod.Get, MailDeliveryRequeueRoutes.HeldPath, kind)).StatusCode,
            (await f.SendAsync(HttpMethod.Get, MailDeliveryRequeueRoutes.FailedPath, kind)).StatusCode,
            (await f.SendAsync(HttpMethod.Post, HeldRequeue(_exhausted), kind)).StatusCode,
            (await f.SendAsync(HttpMethod.Post, OutboundRequeue(_failed), kind)).StatusCode,
        };

        Assert.All(statuses, s => Assert.Equal(HttpStatusCode.Forbidden, s));
        Assert.Empty(f.Store.Requeued);
        Assert.Empty(f.Audit.Rows);
    }

    [Fact]
    public async Task An_anonymous_caller_is_unauthorised_and_the_rate_bucket_status_passes_through()
    {
        await using var f = new Fixture();

        using var anonymous = await f.SendAsync(HttpMethod.Post, HeldRequeue(_exhausted), null);
        using var limited = await f.SendAsync(HttpMethod.Get, MailDeliveryRequeueRoutes.HeldPath, "limited");

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Empty(f.Store.Requeued);
        Assert.Empty(f.Audit.Rows);
    }

    [Fact]
    public async Task A_requeue_applies_only_to_the_right_state_unknown_is_404_and_not_eligible_is_409()
    {
        await using var f = new Fixture();

        using var heldUnder = await f.SendAsync(HttpMethod.Post, HeldRequeue(_underCap), "owner");
        using var heldUnknown = await f.SendAsync(HttpMethod.Post, HeldRequeue(_unknown), "owner");
        using var outboundSent = await f.SendAsync(HttpMethod.Post, OutboundRequeue(_sent), "owner");
        using var outboundUnknown = await f.SendAsync(HttpMethod.Post, OutboundRequeue(_unknown), "owner");
        using var badId = await f.SendAsync(HttpMethod.Post, "/mail/delivery/held/not-a-guid/requeue", "owner");

        Assert.Equal(HttpStatusCode.Conflict, heldUnder.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, heldUnknown.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, outboundSent.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, outboundUnknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badId.StatusCode);
        Assert.Empty(f.Store.Requeued);
    }

    [Fact]
    public async Task A_second_requeue_of_the_same_row_is_a_conflict_not_a_second_requeue()
    {
        await using var f = new Fixture();

        using var first = await f.SendAsync(HttpMethod.Post, OutboundRequeue(_failed), "owner");
        using var second = await f.SendAsync(HttpMethod.Post, OutboundRequeue(_failed), "owner");

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
        Assert.Single(f.Store.Requeued);
    }

    [Fact]
    public async Task Without_the_store_or_the_audit_seam_every_route_fails_closed_with_503()
    {
        await using var noStore = new Fixture(withStore: false);
        await using var noAudit = new Fixture(withAudit: false);

        using var list = await noStore.SendAsync(HttpMethod.Get, MailDeliveryRequeueRoutes.HeldPath, "owner");
        using var requeue = await noStore.SendAsync(HttpMethod.Post, HeldRequeue(_exhausted), "owner");
        using var unaudited = await noAudit.SendAsync(HttpMethod.Post, HeldRequeue(_exhausted), "owner");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, list.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, requeue.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unaudited.StatusCode);
        Assert.Empty(noAudit.Store.Requeued);
    }

    [Fact]
    public async Task A_failed_audit_write_means_no_requeue_and_a_throwing_store_is_503_without_its_message()
    {
        await using var f = new Fixture();
        f.Audit.Fails = true;

        using var audited = await f.SendAsync(HttpMethod.Post, HeldRequeue(_exhausted), "owner");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, audited.StatusCode);
        Assert.Empty(f.Store.Requeued);

        f.Audit.Fails = false;
        f.Store.Throws = true;
        using var list = await f.SendAsync(HttpMethod.Get, MailDeliveryRequeueRoutes.FailedPath, "owner");
        using var requeue = await f.SendAsync(HttpMethod.Post, OutboundRequeue(_failed), "owner");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, list.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, requeue.StatusCode);
        Assert.DoesNotContain("leak", await requeue.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }
}
