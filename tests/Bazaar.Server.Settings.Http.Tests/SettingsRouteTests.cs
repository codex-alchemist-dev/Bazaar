using System.Net;
using System.Net.Http.Headers;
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

    // Every key except agent.limit and backup.days is declared; the secret-named ones must still be hidden.
    private static readonly SettingScopeCatalogue _scopes = CreateScopes();

    private static SettingScopeCatalogue CreateScopes()
    {
        var scopes = new SettingScopeCatalogue();
        scopes.Register("agent", SettingScope.Tenant);
        return scopes;
    }

    private static readonly string[] _declared =
        ["host.flag", "host.mode", "host.allowed", "identity.app_id_ref", "mail.smtp_password", "gateway.api_key", "github.app.token"];

    private WebApplication _app = null!;
    private HttpClient _client = null!;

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
        builder.Services.AddSingleton(new SettingRegistry(keys, _scopes));
        builder.Services.AddSingleton<IInstallSettingValues>(new FakeValues(stored));
        builder.Services.AddClientVisibleSettings(_declared);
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
        Assert.Equal(["host.allowed", "host.flag", "host.mode", "identity.app_id_ref"], byName.Keys.Order(StringComparer.Ordinal).ToArray());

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
    public async Task There_is_no_write_route()
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/settings/host.flag");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "owner");
        using var put = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);

        using var post = new HttpRequestMessage(HttpMethod.Post, "/settings");
        post.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "owner");
        using var postResponse = await _client.SendAsync(post, Ct);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, postResponse.StatusCode);
    }
}
