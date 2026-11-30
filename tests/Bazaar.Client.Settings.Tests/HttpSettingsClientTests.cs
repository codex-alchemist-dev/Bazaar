using Cdax.Core;
using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;
using Cdax.Settings;

namespace Bazaar.Client.Settings.Tests;

public class HttpSettingsClientTests
{
    // The resilience breaker is keyed by client name and authority and shared process-wide, so a test that answers 401/403
    // would open it for every later test on the same authority. Each test gets its own port, hence its own breaker.
    private static int _nextPort = 5000;

    private static ServerEndpoint NewEndpoint() => new(new Uri($"http://localhost:{Interlocked.Increment(ref _nextPort)}/"), "tok");

    private const string _body = """
        {"actor":{"id":"abc","roles":["owner","operator"]},"settings":[
          {"name":"host.flag","scope":"install","whoMayChange":["operator"],"approvalTier":"none","description":"A switch.","valueType":"bool","choices":null,"defaultJson":"false","valueJson":"true","clientWritable":true},
          {"name":"backup.days","scope":"install","whoMayChange":["operator"],"approvalTier":"none","description":"Days.","valueType":"int","choices":null,"defaultJson":"7","valueJson":null},
          {"name":"host.mode","scope":"install","whoMayChange":["owner"],"approvalTier":"tier2","description":"A mode.","valueType":"enum","choices":["quiet","loud_mode"],"defaultJson":"\"quiet\"","valueJson":null,"clientWritable":true},
          {"name":"host.allowed","scope":"install","whoMayChange":["operator"],"approvalTier":"none","description":"Hosts.","valueType":"list","choices":null,"defaultJson":"[\"a\"]","valueJson":null}
        ]}
        """;

    [Fact]
    public async Task Lists_with_the_bearer_token_and_parses_the_snapshot()
    {
        var handler = new StubHandler(HttpStatusCode.OK, _body);
        var client = HttpSettingsClient.Create(NewEndpoint(), handler);

        var snapshot = await client.ListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Get, handler.Method);
        Assert.Equal("/settings", handler.Path);
        Assert.Equal("Bearer tok", handler.Authorization);
        Assert.Equal("abc", snapshot.Actor.Principal.Id);
        Assert.Equal(SettingRole.Owner | SettingRole.Operator, snapshot.Actor.Roles);
        Assert.Equal(["host.flag", "backup.days", "host.mode", "host.allowed"], snapshot.Entries.Select(e => e.Definition.Name).ToArray());

        var flag = snapshot.Entries[0];
        Assert.Equal("true", flag.ValueJson);
        Assert.Equal(typeof(bool), flag.Definition.ValueType);
        Assert.Equal("false", flag.Definition.DefaultValueJson);
        Assert.Equal(SettingRole.Operator, flag.Definition.WhoMayChange);
        Assert.Null(snapshot.Entries[1].ValueJson);
        Assert.Equal(typeof(int), snapshot.Entries[1].Definition.ValueType);
        Assert.Equal(ApprovalTier.Tier2, snapshot.Entries[2].Definition.ApprovalTier);
    }

    [Fact]
    public async Task Get_finds_one_key_and_returns_null_for_an_unknown_one()
    {
        var client = HttpSettingsClient.Create(NewEndpoint(), new StubHandler(HttpStatusCode.OK, _body));

        Assert.Equal("true", (await client.GetAsync("host.flag", TestContext.Current.CancellationToken))?.ValueJson);
        Assert.Null(await client.GetAsync("nope", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_change_is_sent_as_a_put_with_the_bearer_and_the_answer_is_mapped()
    {
        var handler = new StubHandler(HttpStatusCode.OK, "{\"key\":\"host.flag\",\"outcome\":\"accepted\",\"reason\":null}");
        var client = HttpSettingsClient.Create(NewEndpoint(), handler);

        var result = await client.SetAsync("host.flag", "false", TestContext.Current.CancellationToken);

        Assert.Equal(SettingWriteOutcome.Accepted, result.Outcome);
        Assert.Equal(HttpMethod.Put, handler.Method);
        Assert.Equal("/settings/host.flag", handler.Path);
        Assert.Equal("Bearer tok", handler.Authorization);
        Assert.Equal("{\"value\":false}", handler.RequestBody);
    }

    [Theory]
    [InlineData(HttpStatusCode.Accepted, "{\"outcome\":\"pending_approval\",\"reason\":\"held\"}", SettingWriteOutcome.PendingApproval, "held")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "{\"outcome\":\"rejected\",\"reason\":\"too big\"}", SettingWriteOutcome.Rejected, "too big")]
    [InlineData(HttpStatusCode.NotFound, "", SettingWriteOutcome.Rejected, HttpSettingsClient.ChangesUnavailableText)]
    [InlineData(HttpStatusCode.Forbidden, "", SettingWriteOutcome.Rejected, HttpSettingsClient.ChangesUnavailableText)]
    public async Task Server_answers_map_to_outcomes(HttpStatusCode status, string body, SettingWriteOutcome outcome, string reason)
    {
        var client = HttpSettingsClient.Create(NewEndpoint(), new StubHandler(status, body));

        var result = await client.SetAsync("host.flag", "false", TestContext.Current.CancellationToken);

        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(reason, result.Reason);
    }

    [Fact]
    public async Task A_server_error_on_a_change_throws()
    {
        var client = HttpSettingsClient.Create(NewEndpoint(), new StubHandler(HttpStatusCode.InternalServerError, "{}"));

        await Assert.ThrowsAsync<HttpRequestException>(async () => await client.SetAsync("host.flag", "false", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_registry_definition_accepts_a_change_only_for_a_client_writable_key_the_actor_may_change()
    {
        var client = HttpSettingsClient.Create(NewEndpoint(), new StubHandler(HttpStatusCode.OK, _body));
        var snapshot = await client.ListAsync(TestContext.Current.CancellationToken);

        // host.flag is marked clientWritable; backup.days is not (no flag means read-only); host.mode is writable and Tier 2.
        Assert.Equal(SettingWriteOutcome.Accepted, snapshot.Entries[0].Definition.Evaluate(snapshot.Actor, JsonElement.Parse("false")).Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, snapshot.Entries[1].Definition.Evaluate(snapshot.Actor, JsonElement.Parse("3")).Outcome);
        Assert.Equal(SettingWriteOutcome.PendingApproval, snapshot.Entries[2].Definition.Evaluate(snapshot.Actor, JsonElement.Parse("\"loud_mode\"")).Outcome);
        var agent = new SettingActor(Principal.Agent("x"), SettingRole.None);
        Assert.Equal(SettingWriteOutcome.Rejected, snapshot.Entries[0].Definition.Evaluate(agent, JsonElement.Parse("false")).Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_non_200_answer_throws(HttpStatusCode status)
    {
        var client = HttpSettingsClient.Create(NewEndpoint(), new StubHandler(status, "{}"));

        await Assert.ThrowsAsync<HttpRequestException>(async () => await client.ListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_pane_lists_the_items_and_shows_a_refusal_for_a_read_only_key()
    {
        var client = HttpSettingsClient.Create(NewEndpoint(), new StubHandler(HttpStatusCode.OK, _body));
        var pane = new SettingsPaneViewModel(new PaneDescriptor(PaneKinds.Settings, "Settings", string.Empty, JsonElement.Parse("{}")), client);

        await pane.LoadAsync(TestContext.Current.CancellationToken);

        Assert.True(pane.IsConnected);
        Assert.Equal(4, pane.Rows.Count);
        var days = pane.Rows.Single(r => r.Name == "backup.days");
        days.Draft = "3";
        Assert.False(days.CanSave);
        Assert.Contains("cannot be changed from here", days.Error, StringComparison.Ordinal);
        var flag = pane.Rows.Single(r => r.Name == "host.flag");
        Assert.Equal("true", flag.CurrentText);
        flag.Draft = "false";
        Assert.True(flag.CanSave);
    }

    [AvaloniaFact]
    public async Task The_headless_view_lists_the_items_from_the_http_client()
    {
        var client = HttpSettingsClient.Create(NewEndpoint(), new StubHandler(HttpStatusCode.OK, _body));
        var pane = new SettingsPaneViewModel(new PaneDescriptor(PaneKinds.Settings, "Settings", string.Empty, JsonElement.Parse("{}")), client);
        await pane.LoadAsync(TestContext.Current.CancellationToken);

        var view = SettingsPaneView.Create(pane);
        var texts = view.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToArray();

        Assert.Contains("host", texts);
        Assert.Contains("backup", texts);
        Assert.Contains(texts, t => t.Contains("host.flag", StringComparison.Ordinal));
        Assert.Contains(texts, t => t.Contains("A switch.", StringComparison.Ordinal));
    }

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }

        public string? Path { get; private set; }

        public string? Authorization { get; private set; }

        public int Calls { get; private set; }

        public string? RequestBody { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Method = request.Method;
            Path = request.RequestUri?.AbsolutePath;
            Authorization = request.Headers.Authorization?.ToString();
            RequestBody = request.Content is null ? null : request.Content.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
