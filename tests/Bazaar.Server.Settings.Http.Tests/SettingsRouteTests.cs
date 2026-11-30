using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Wire.Connection;
using Cdax.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Settings.Http.Tests;

public sealed class SettingsRouteTests : IAsyncLifetime
{
    private enum Mode
    {
        Quiet,
        LoudMode,
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeValues(Dictionary<string, string> stored) : IInstallSettingValues
    {
        public Task<IReadOnlyDictionary<string, string>> ReadAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(stored);
    }

    // Mirrors the real store: evaluate against the registry (type, validator and floors, role, approval), audit, then keep the value.
    private sealed class FakeStore(SettingRegistry registry, ISettingAuditSink audit, Dictionary<string, string> stored) : ISettingStore
    {
        public List<string> Writes { get; } = [];

        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default)
        {
            if (!registry.TryGet(key, out var definition) || definition is null)
            {
                return new SettingWriteResult(key, SettingWriteOutcome.Rejected, ApprovalTier.None, "unknown");
            }

            var evaluation = definition.Evaluate(actor, value);
            await audit.AppendAsync(
                new SettingChangeAudit(key, definition.Scope, scopeId, actor.Action, evaluation.Outcome, null, evaluation.ValueJson, evaluation.Reason),
                cancellationToken);
            if (evaluation.Outcome == SettingWriteOutcome.Accepted)
            {
                stored[key] = evaluation.ValueJson;
                Writes.Add(key);
            }

            return new SettingWriteResult(key, evaluation.Outcome, evaluation.ApprovalTier, evaluation.Reason);
        }
    }

    // Every key except agent.limit and backup.days is declared; the secret-named ones must still be hidden.
    private static readonly SettingScopeCatalogue _scopes = CreateScopes();

    private static SettingScopeCatalogue CreateScopes()
    {
        var scopes = new SettingScopeCatalogue();
        scopes.Register("agent", SettingScope.Tenant);
        return scopes;
    }

    private static readonly string[] _declared =
        ["host.flag", "host.mode", "host.allowed", "host.port", "host.bind", "identity.app_id_ref", "mail.smtp_password", "gateway.api_key", "github.app.token"];

    // backup.days is writable-declared but not visible; gateway.api_key is secret-named; host.allowed is visible only.
    private static readonly string[] _writable = ["host.flag", "host.mode", "host.port", "host.bind", "backup.days", "gateway.api_key", "mail.smtp_password"];

    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private InMemorySettingAuditSink _audit = null!;
    private FakeStore _store = null!;
    private Dictionary<string, string> _stored = null!;

    public async ValueTask InitializeAsync()
    {
        SettingDefinition[] keys =
        [
            new SettingKey<bool>("host.flag", false, SettingScope.Install, SettingRole.Operator, "A switch."),
            new SettingKey<int>("backup.days", 7, SettingScope.Install, SettingRole.Operator, "Days."),
            new SettingKey<Mode>("host.mode", Mode.Quiet, SettingScope.Install, SettingRole.Owner, "A mode.", ApprovalTier.Tier2),
            new SettingKey<IReadOnlyList<string>>("host.allowed", ["a"], SettingScope.Install, SettingRole.Operator, "Hosts."),
            new SettingKey<string>("agent.limit", "x", SettingScope.Parse("agent"), SettingRole.Operator, "Agent scoped."),
            new SettingKey<string>("mail.smtp_password", "hunter2-default", SettingScope.Install, SettingRole.Owner, "A password."),
            new SettingKey<string>("gateway.api_key", "k-default", SettingScope.Install, SettingRole.Owner, "A key."),
            new SettingKey<string>("github.app.token", "t-default", SettingScope.Install, SettingRole.Owner, "A token."),
            new SettingKey<string>("identity.app_id_ref", "secret://bazaar/app", SettingScope.Install, SettingRole.Owner, "A reference to a secret."),
            new SettingKey<int>("host.port", 8080, SettingScope.Install, SettingRole.Operator, "A port.", validate: v => v is < 1 or > 65535 ? "host.port must be from 1 to 65535." : null),
            new SettingKey<string>("host.bind", "127.0.0.1", SettingScope.Install, SettingRole.Operator, "A bind address.", validate: v => v == "127.0.0.1" ? null : "host.bind must stay loopback (floor)."),
        ];
        var stored = new Dictionary<string, string>
        {
            ["host.flag"] = "true",
            ["mail.smtp_password"] = "\"hunter2-stored\"",
            ["gateway.api_key"] = "\"k-stored\"",
            ["github.app.token"] = "\"t-stored\"",
        };
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        var registry = new SettingRegistry(keys, _scopes);
        _audit = new InMemorySettingAuditSink();
        _stored = stored;
        _store = new FakeStore(registry, _audit, stored);
        builder.Services.AddSingleton(registry);
        builder.Services.AddSingleton<ISettingStore>(_store);
        builder.Services.AddSingleton<IInstallSettingValues>(new FakeValues(stored));
        builder.Services.AddClientVisibleSettings(_declared);
        builder.Services.AddClientWritableSettings(_writable);
        _app = builder.Build();
        _app.MapBazaarSettingsRoutes(GuardAsync);
        await _app.StartAsync(Ct);
        _client = _app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    // Stands in for HttpSurfaceEndpoints.Guarded: bearer is the principal kind; none or unknown is 401.
    private static Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        return token is "owner" or "human" or "agent"
            ? run(http, new PrincipalRef(Guid.Parse("11111111-1111-1111-1111-111111111111"), token))
            : Task.FromResult(Results.StatusCode(StatusCodes.Status401Unauthorized));
    }

    private Task<HttpResponseMessage> GetAsync(string? bearer, string path = "/settings")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return _client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task Without_a_credential_the_route_answers_401()
    {
        using var response = await GetAsync(null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("human")]
    [InlineData("agent")]
    public async Task A_non_owner_gets_403(string kind)
    {
        using var response = await GetAsync(kind);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task The_owner_gets_the_registry_with_values_and_the_actor()
    {
        using var response = await GetAsync("owner");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var root = doc.RootElement;

        Assert.Equal("11111111111111111111111111111111", root.GetProperty("actor").GetProperty("id").GetString());
        Assert.Equal(["owner", "operator"], root.GetProperty("actor").GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToArray());

        var byName = root.GetProperty("settings").EnumerateArray().ToDictionary(e => e.GetProperty("name").GetString()!);
        Assert.Equal(["host.allowed", "host.bind", "host.flag", "host.mode", "host.port", "identity.app_id_ref"], byName.Keys.Order(StringComparer.Ordinal).ToArray());

        var flag = byName["host.flag"];
        Assert.Equal("bool", flag.GetProperty("valueType").GetString());
        Assert.Equal("install", flag.GetProperty("scope").GetString());
        Assert.Equal("true", flag.GetProperty("valueJson").GetString());
        Assert.Equal("false", flag.GetProperty("defaultJson").GetString());
        Assert.Equal(["operator"], flag.GetProperty("whoMayChange").EnumerateArray().Select(r => r.GetString()!).ToArray());
        Assert.Equal("none", flag.GetProperty("approvalTier").GetString());

        var mode = byName["host.mode"];
        Assert.Equal("enum", mode.GetProperty("valueType").GetString());
        Assert.Equal(["quiet", "loud_mode"], mode.GetProperty("choices").EnumerateArray().Select(c => c.GetString()!).ToArray());
        Assert.Equal("tier2", mode.GetProperty("approvalTier").GetString());
        Assert.Equal(["owner"], mode.GetProperty("whoMayChange").EnumerateArray().Select(r => r.GetString()!).ToArray());

        Assert.Equal("list", byName["host.allowed"].GetProperty("valueType").GetString());
    }

    [Fact]
    public async Task An_undeclared_setting_is_never_returned_definition_or_value()
    {
        using var response = await GetAsync("owner");
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.DoesNotContain("backup.days", text, StringComparison.Ordinal);
        Assert.DoesNotContain("agent.limit", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Days.\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_no_declaration_the_list_is_empty()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddSingleton(new SettingRegistry([new SettingKey<bool>("host.flag", false, SettingScope.Install, SettingRole.Operator, "A switch.")]));
        builder.Services.AddSingleton<IInstallSettingValues>(new FakeValues(new Dictionary<string, string> { ["host.flag"] = "true" }));
        await using var app = builder.Build();
        app.MapBazaarSettingsRoutes(GuardAsync);
        await app.StartAsync(Ct);
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/settings");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "owner");

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Empty(doc.RootElement.GetProperty("settings").EnumerateArray());
    }

    [Fact]
    public async Task Secret_valued_settings_are_left_out_whole()
    {
        using var response = await GetAsync("owner");
        var text = await response.Content.ReadAsStringAsync(Ct);
        foreach (var leaked in new[] { "smtp_password", "api_key", "github.app.token", "hunter2", "k-stored", "k-default", "t-stored", "t-default" })
        {
            Assert.DoesNotContain(leaked, text, StringComparison.Ordinal);
        }

        // A reference to a secret is not a secret.
        Assert.Contains("identity.app_id_ref", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("mail.smtp_password", true)]
    [InlineData("gateway.api_key", true)]
    [InlineData("gateway.apikey", true)]
    [InlineData("github.app.token", true)]
    [InlineData("identity.secret", true)]
    [InlineData("identity.app_id_ref", false)]
    [InlineData("security.approval.expiry_hours", false)]
    [InlineData("identity.merge_credential", false)]
    public void IsSecret_matches_secret_words_by_segment(string name, bool expected) =>
        Assert.Equal(expected, SettingsRoutes.IsSecret(name));

    [Fact]
    public async Task Post_to_the_list_is_not_allowed()
    {
        using var post = new HttpRequestMessage(HttpMethod.Post, "/settings");
        post.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "owner");
        using var postResponse = await _client.SendAsync(post, Ct);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, postResponse.StatusCode);
    }

    private async Task<HttpResponseMessage> PutAsync(string? bearer, string key, string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/settings/" + key)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return await _client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task Put_without_a_credential_answers_401()
    {
        using var response = await PutAsync(null, "host.flag", "{\"value\":false}");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_store.Writes);
    }

    [Theory]
    [InlineData("human")]
    [InlineData("agent")]
    public async Task Put_by_a_non_owner_gets_403_and_writes_nothing(string kind)
    {
        using var response = await PutAsync(kind, "host.flag", "{\"value\":false}");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_store.Writes);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task Put_by_the_owner_writes_audits_and_does_not_echo_the_value()
    {
        using var response = await PutAsync("owner", "host.flag", "{\"value\":false}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        using var doc = JsonDocument.Parse(text);
        Assert.Equal("accepted", doc.RootElement.GetProperty("outcome").GetString());
        Assert.Equal("host.flag", doc.RootElement.GetProperty("key").GetString());
        Assert.Equal("false", _stored["host.flag"]);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal("host.flag", entry.Key);
        Assert.Equal(SettingWriteOutcome.Accepted, entry.Outcome);
        Assert.Equal("user:11111111111111111111111111111111", entry.Actor.ToString());
        Assert.DoesNotContain("false", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Put_that_needs_approval_is_held_with_202_and_nothing_is_stored()
    {
        using var response = await PutAsync("owner", "host.mode", "{\"value\":\"loud_mode\"}");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Empty(_store.Writes);
        Assert.Equal(SettingWriteOutcome.PendingApproval, Assert.Single(_audit.Entries).Outcome);
    }

    [Theory]
    [InlineData("backup.days")]
    [InlineData("agent.limit")]
    [InlineData("no.such.key")]
    [InlineData("host.allowed")]
    [InlineData("gateway.api_key")]
    [InlineData("mail.smtp_password")]
    public async Task Put_to_an_undeclared_or_non_writable_key_answers_the_same_empty_404_and_never_writes(string key)
    {
        using var response = await PutAsync("owner", key, "{\"value\":1}");
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(string.Empty, text);
        Assert.Empty(_store.Writes);
        Assert.Empty(_audit.Entries);
        Assert.DoesNotContain("1", _stored.Values);
    }

    [Fact]
    public async Task Put_with_the_wrong_type_or_range_is_refused_422_and_audited_rejected()
    {
        using var wrongType = await PutAsync("owner", "host.flag", "{\"value\":\"yes\"}");
        using var outOfRange = await PutAsync("owner", "host.port", "{\"value\":70000}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongType.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, outOfRange.StatusCode);
        Assert.Contains("1 to 65535", await outOfRange.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Empty(_store.Writes);
        Assert.All(_audit.Entries, e => Assert.Equal(SettingWriteOutcome.Rejected, e.Outcome));
        Assert.Equal("true", _stored["host.flag"]);
    }

    [Fact]
    public async Task Put_that_loosens_a_floor_is_refused()
    {
        using var response = await PutAsync("owner", "host.bind", "{\"value\":\"0.0.0.0\"}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("loopback", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.False(_stored.ContainsKey("host.bind"));
    }

    [Fact]
    public void A_security_setting_can_never_be_declared_client_writable()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentException>(() => services.AddClientWritableSettings("security.approval.task_scope_minutes"));
    }

    [Fact]
    public async Task Put_to_a_security_key_is_refused_even_if_a_hand_built_declaration_allows_it()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        var registry = new SettingRegistry([new SettingKey<int>("security.approval.task_scope_minutes", 60, SettingScope.Install, SettingRole.Owner, "Scope.")]);
        var store = new FakeStore(registry, new InMemorySettingAuditSink(), []);
        builder.Services.AddSingleton(registry);
        builder.Services.AddSingleton<ISettingStore>(store);
        builder.Services.AddSingleton<IClientVisibleSettings>(new AllowAll());
        builder.Services.AddSingleton<IClientWritableSettings>(new AllowAll());
        await using var app = builder.Build();
        app.MapBazaarSettingsRoutes(GuardAsync);
        await app.StartAsync(Ct);
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, "/settings/security.approval.task_scope_minutes")
        {
            Content = new StringContent("{\"value\":9999}", Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "owner");

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(store.Writes);
    }

    private sealed class AllowAll : IClientVisibleSettings, IClientWritableSettings
    {
        public bool IsVisible(string name) => true;

        public bool IsWritable(string name) => true;
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"other\":1}")]
    public async Task Put_with_a_malformed_body_answers_400(string body)
    {
        using var response = await PutAsync("owner", "host.flag", body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_store.Writes);
    }

    [Fact]
    public async Task Put_with_an_oversized_body_answers_413()
    {
        using var response = await PutAsync("owner", "host.flag", "{\"value\":\"" + new string('a', SettingsRoutes.MaxBodyBytes) + "\"}");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(_store.Writes);
    }

    // The real HttpSettingsClient against the real route: bearer "owner" is the credential the stand-in guard accepts.
    private Bazaar.Client.Settings.HttpSettingsClient ClientFor(string token) =>
        new(new HttpClient(_app.GetTestServer().CreateHandler()) { BaseAddress = new Uri("http://localhost/") }, () => token);

    [Fact]
    public async Task Client_round_trip_lists_writes_and_reads_back()
    {
        var client = ClientFor("owner");

        var before = await client.ListAsync(Ct);
        var flag = before.Entries.Single(e => e.Definition.Name == "host.flag");
        Assert.Equal("true", flag.ValueJson);
        Assert.Equal(SettingWriteOutcome.Accepted, flag.Definition.Evaluate(before.Actor, JsonElement.Parse("false")).Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, before.Entries.Single(e => e.Definition.Name == "host.allowed")
            .Definition.Evaluate(before.Actor, JsonElement.Parse("[]")).Outcome);

        var accepted = await client.SetAsync("host.flag", "false", Ct);
        Assert.Equal(SettingWriteOutcome.Accepted, accepted.Outcome);
        Assert.Equal("false", (await client.GetAsync("host.flag", Ct))?.ValueJson);

        var held = await client.SetAsync("host.mode", "\"loud_mode\"", Ct);
        Assert.Equal(SettingWriteOutcome.PendingApproval, held.Outcome);

        var invalid = await client.SetAsync("host.port", "70000", Ct);
        Assert.Equal(SettingWriteOutcome.Rejected, invalid.Outcome);
        Assert.Contains("1 to 65535", invalid.Reason, StringComparison.Ordinal);

        var undeclared = await client.SetAsync("backup.days", "3", Ct);
        Assert.Equal(SettingWriteOutcome.Rejected, undeclared.Outcome);
        Assert.False(_stored.ContainsKey("backup.days"));

        var restored = await client.SetAsync("host.flag", "true", Ct);
        Assert.Equal(SettingWriteOutcome.Accepted, restored.Outcome);
        var human = await ClientFor("human").SetAsync("host.flag", "false", Ct);
        Assert.Equal(SettingWriteOutcome.Rejected, human.Outcome);
        Assert.Equal("true", _stored["host.flag"]);
    }

    [Fact]
    public async Task The_list_marks_which_keys_are_client_writable()
    {
        using var response = await GetAsync("owner");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var byName = doc.RootElement.GetProperty("settings").EnumerateArray().ToDictionary(e => e.GetProperty("name").GetString()!);

        Assert.True(byName["host.flag"].GetProperty("clientWritable").GetBoolean());
        Assert.True(byName["host.port"].GetProperty("clientWritable").GetBoolean());
        Assert.False(byName["host.allowed"].GetProperty("clientWritable").GetBoolean());
    }
}
