using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Bazaar.Secrets;
using Bazaar.Server.Identity;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Mail.BuiltIn.Identity.Http.Tests;

public sealed class MailCredentialRouteTests
{
    private const string _alice = "alice@bazaar.test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class MemoryStore : IMailboxCredentialStore
    {
        private readonly ConcurrentDictionary<Guid, MailboxCredentialRecord> _rows = new();

        public IReadOnlyCollection<MailboxCredentialRecord> All => [.. _rows.Values];

        public Task<bool> TryAddAsync(MailboxCredentialRecord record, int activeCap, DateTimeOffset now, CancellationToken ct)
        {
            lock (_rows)
            {
                if (_rows.Values.Count(r => r.Mailbox == record.Mailbox && r.IsActive(now)) >= activeCap)
                {
                    return Task.FromResult(false);
                }

                _rows[record.Id] = record;
                return Task.FromResult(true);
            }
        }

        public Task<IReadOnlyList<MailboxCredentialRecord>> ListActiveAsync(MailboxRef mailbox, DateTimeOffset now, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MailboxCredentialRecord>>([.. _rows.Values.Where(r => r.Mailbox == mailbox && r.IsActive(now))]);

        public Task<MailboxCredentialRecord?> FindAsync(Guid credentialId, CancellationToken ct) =>
            Task.FromResult(_rows.TryGetValue(credentialId, out var row) ? row : null);

        public Task<bool> RevokeAsync(Guid credentialId, DateTimeOffset now, CancellationToken ct)
        {
            lock (_rows)
            {
                if (!_rows.TryGetValue(credentialId, out var row) || row.RevokedAt is not null)
                {
                    return Task.FromResult(false);
                }

                _rows[credentialId] = row with { RevokedAt = now };
                return Task.FromResult(true);
            }
        }
    }

    private sealed class MemorySecrets : ISecretStore
    {
        private readonly ConcurrentDictionary<string, byte[]> _values = new();

        public Task PutAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretValue value, CancellationToken ct)
        {
            _values[scope.Key + "/" + name.Value] = value.Bytes.ToArray();
            return Task.CompletedTask;
        }

        public Task<SecretValue> GetAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretPurpose purpose, CancellationToken ct) =>
            _values.TryGetValue(scope.Key + "/" + name.Value, out var bytes)
                ? Task.FromResult(new SecretValue(bytes))
                : Task.FromException<SecretValue>(new SecretNotFoundException("not found"));

        public Task DeleteAsync(SecretCaller caller, SecretScope scope, SecretName name, CancellationToken ct) => Task.CompletedTask;

        public Task CryptoEraseAsync(SecretCaller caller, AgentId agent, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class RecordingAudit : IIdentityAudit
    {
        public List<(string Kind, string Payload)> Rows { get; } = [];

        public Task AppendAsync(string kind, string payloadJson, CancellationToken ct)
        {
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

        public Fixture(bool withService = true, int cap = 10)
        {
            Audit = new RecordingAudit();
            Store = new MemoryStore();
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddRouting();
            if (withService)
            {
                var options = new MailboxCredentialOptions { MaxActivePerMailbox = cap };
                builder.Services.AddSingleton(options);
                builder.Services.AddSingleton<IMailboxCredentialStore>(Store);
                builder.Services.AddSingleton<ISecretStore>(new MemorySecrets());
                builder.Services.AddSingleton<IIdentityAudit>(Audit);
                builder.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero)));
                builder.Services.AddBazaarMailBuiltInIdentity();
            }

            _app = builder.Build();
            _app.MapBazaarMailCredentialRoutes(GuardAsync);
            _app.StartAsync(Ct).GetAwaiter().GetResult();
            Client = _app.GetTestClient();
        }

        public RecordingAudit Audit { get; }

        public MemoryStore Store { get; }

        public HttpClient Client { get; }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
        }

        public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? bearer, object? body = null)
        {
            var request = new HttpRequestMessage(method, path);
            if (bearer is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            }

            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            return Client.SendAsync(request, Ct);
        }

        public async Task<(string Secret, Guid Id)> IssueAsync(string label = "laptop", string mailbox = _alice)
        {
            using var response = await SendAsync(HttpMethod.Post, MailCredentialRoutes.Path, "owner", new { mailbox, label });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            return (doc.RootElement.GetProperty("secret").GetString()!, doc.RootElement.GetProperty("credentialId").GetGuid());
        }
    }

    // Stands in for HttpSurfaceEndpoints.Guarded: the bearer is the principal kind; none or unknown is 401, "limited" is the rate bucket's 429.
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

    [Fact]
    public async Task The_owner_issues_a_credential_and_sees_the_secret_once_with_no_store_headers()
    {
        await using var f = new Fixture();

        using var response = await f.SendAsync(HttpMethod.Post, MailCredentialRoutes.Path, "owner", new { mailbox = _alice, label = "laptop" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        Assert.Contains("no-cache", response.Headers.Pragma.ToString());
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var secret = doc.RootElement.GetProperty("secret").GetString()!;
        var id = doc.RootElement.GetProperty("credentialId").GetGuid();
        Assert.StartsWith("bmc_", secret, StringComparison.Ordinal);
        Assert.Equal(id.ToString("N")[..8], doc.RootElement.GetProperty("idPrefix").GetString());
        Assert.Contains(id.ToString("N")[..8], secret, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("human")]
    [InlineData("agent")]
    public async Task A_non_owner_principal_is_denied_on_every_route_and_nothing_is_issued(string kind)
    {
        await using var f = new Fixture();
        var (_, id) = await f.IssueAsync();

        using var issue = await f.SendAsync(HttpMethod.Post, MailCredentialRoutes.Path, kind, new { mailbox = _alice, label = "x" });
        using var list = await f.SendAsync(HttpMethod.Get, MailCredentialRoutes.Path + "?mailbox=" + _alice, kind);
        using var revoke = await f.SendAsync(HttpMethod.Delete, MailCredentialRoutes.Path + "/" + id, kind);

        Assert.Equal(HttpStatusCode.Forbidden, issue.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, revoke.StatusCode);
        Assert.Single(f.Store.All);
        Assert.Null(f.Store.All.Single().RevokedAt);
    }

    [Fact]
    public async Task An_anonymous_caller_is_unauthorised_and_the_rate_bucket_status_passes_through()
    {
        await using var f = new Fixture();

        using var anonymous = await f.SendAsync(HttpMethod.Post, MailCredentialRoutes.Path, null, new { mailbox = _alice, label = "x" });
        using var limited = await f.SendAsync(HttpMethod.Get, MailCredentialRoutes.Path + "?mailbox=" + _alice, "limited");

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Empty(f.Store.All);
    }

    [Fact]
    public async Task The_list_has_metadata_only_and_never_the_secret()
    {
        await using var f = new Fixture();
        var (secret, id) = await f.IssueAsync("phone");

        using var response = await f.SendAsync(HttpMethod.Get, MailCredentialRoutes.Path + "?mailbox=" + _alice, "owner");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hash", text, StringComparison.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(text);
        var row = doc.RootElement.EnumerateArray().Single();
        Assert.Equal(id, row.GetProperty("credentialId").GetGuid());
        Assert.Equal("phone", row.GetProperty("label").GetString());
        Assert.Equal(id.ToString("N")[..8], row.GetProperty("idPrefix").GetString());
        Assert.False(row.GetProperty("revoked").GetBoolean());
    }

    [Fact]
    public async Task Revoke_removes_the_credential_from_the_list_and_a_second_revoke_is_not_found()
    {
        await using var f = new Fixture();
        var (_, id) = await f.IssueAsync();

        using var first = await f.SendAsync(HttpMethod.Delete, MailCredentialRoutes.Path + "/" + id, "owner");
        using var second = await f.SendAsync(HttpMethod.Delete, MailCredentialRoutes.Path + "/" + id, "owner");
        using var list = await f.SendAsync(HttpMethod.Get, MailCredentialRoutes.Path + "?mailbox=" + _alice, "owner");
        using var bad = await f.SendAsync(HttpMethod.Delete, MailCredentialRoutes.Path + "/not-a-guid", "owner");

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("[]", await list.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Issue_and_revoke_are_audited_without_the_secret()
    {
        await using var f = new Fixture();
        var (secret, id) = await f.IssueAsync();
        using var revoke = await f.SendAsync(HttpMethod.Delete, MailCredentialRoutes.Path + "/" + id, "owner");

        Assert.Equal(["mail.credential.issued", "mail.credential.revoked"], f.Audit.Rows.Select(r => r.Kind));
        Assert.All(f.Audit.Rows, r => Assert.DoesNotContain(secret, r.Payload, StringComparison.Ordinal));
        Assert.All(f.Audit.Rows, r => Assert.DoesNotContain(_alice, r.Payload, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task The_active_credential_cap_is_mapped_to_a_refusal_without_a_secret()
    {
        await using var f = new Fixture(cap: 1);
        await f.IssueAsync("one");

        using var response = await f.SendAsync(HttpMethod.Post, MailCredentialRoutes.Path, "owner", new { mailbox = _alice, label = "two" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("\"error\":\"refused\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("bmc_", text, StringComparison.Ordinal);
        Assert.Single(f.Store.All);
    }

    [Theory]
    [InlineData("""{"mailbox":"nobody","label":"x"}""")]
    [InlineData("""{"mailbox":"a@b@c","label":"x"}""")]
    [InlineData("""{"mailbox":"alice@bazaar.test"}""")]
    [InlineData("""{"mailbox":"alice@bazaar.test","label":"x","lifetimeSeconds":-5}""")]
    [InlineData("not json")]
    public async Task A_malformed_issue_request_is_a_bad_request(string body)
    {
        await using var f = new Fixture();
        using var request = new HttpRequestMessage(HttpMethod.Post, MailCredentialRoutes.Path)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "owner");

        using var response = await f.Client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(f.Store.All);
    }

    [Fact]
    public async Task A_label_the_service_refuses_is_a_refusal_not_a_server_error()
    {
        await using var f = new Fixture();

        using var response = await f.SendAsync(HttpMethod.Post, MailCredentialRoutes.Path, "owner", new { mailbox = _alice, label = new string('x', 500) });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Without_the_service_every_route_fails_closed_with_503()
    {
        await using var f = new Fixture(withService: false);

        using var issue = await f.SendAsync(HttpMethod.Post, MailCredentialRoutes.Path, "owner", new { mailbox = _alice, label = "x" });
        using var list = await f.SendAsync(HttpMethod.Get, MailCredentialRoutes.Path + "?mailbox=" + _alice, "owner");
        using var revoke = await f.SendAsync(HttpMethod.Delete, MailCredentialRoutes.Path + "/" + Guid.NewGuid(), "owner");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, issue.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, list.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, revoke.StatusCode);
    }

    [Fact]
    public async Task With_no_credential_store_the_issue_route_answers_503_not_500()
    {
        // The Identity module's default store throws "unavailable" on add; the route maps it to 503 and returns no secret.
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddSingleton<ISecretStore>(new MemorySecrets());
        builder.Services.AddSingleton<IIdentityAudit>(new RecordingAudit());
        builder.Services.AddBazaarMailBuiltInIdentity();
        await using var app = builder.Build();
        app.MapBazaarMailCredentialRoutes(GuardAsync);
        await app.StartAsync(Ct);
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, MailCredentialRoutes.Path) { Content = JsonContent.Create(new { mailbox = _alice, label = "x" }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "owner");

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("bmc_", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }
}
