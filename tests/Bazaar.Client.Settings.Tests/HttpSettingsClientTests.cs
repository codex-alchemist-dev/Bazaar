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
    private static readonly ServerEndpoint _endpoint = new(new Uri("http://localhost:5000/"), "tok");

    private const string _body = """
        {"actor":{"id":"abc","roles":["owner","operator"]},"settings":[
          {"name":"host.flag","scope":"install","whoMayChange":["operator"],"approvalTier":"none","description":"A switch.","valueType":"bool","choices":null,"defaultJson":"false","valueJson":"true"},
          {"name":"backup.days","scope":"install","whoMayChange":["operator"],"approvalTier":"none","description":"Days.","valueType":"int","choices":null,"defaultJson":"7","valueJson":null},
          {"name":"host.mode","scope":"install","whoMayChange":["owner"],"approvalTier":"tier2","description":"A mode.","valueType":"enum","choices":["quiet","loud_mode"],"defaultJson":"\"quiet\"","valueJson":null},
          {"name":"host.allowed","scope":"install","whoMayChange":["operator"],"approvalTier":"none","description":"Hosts.","valueType":"list","choices":null,"defaultJson":"[\"a\"]","valueJson":null}
        ]}
        """;

    [Fact]
    public async Task Lists_with_the_bearer_token_and_parses_the_snapshot()
    {
        var handler = new StubHandler(HttpStatusCode.OK, _body);
        var client = HttpSettingsClient.Create(_endpoint, handler);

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
        var client = HttpSettingsClient.Create(_endpoint, new StubHandler(HttpStatusCode.OK, _body));

        Assert.Equal("true", (await client.GetAsync("host.flag", TestContext.Current.CancellationToken))?.ValueJson);
        Assert.Null(await client.GetAsync("nope", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_change_is_refused_and_nothing_is_sent()
    {
        var handler = new StubHandler(HttpStatusCode.OK, _body);
        var client = HttpSettingsClient.Create(_endpoint, handler);

        var result = await client.SetAsync("host.flag", "false", TestContext.Current.CancellationToken);

        Assert.Equal(SettingWriteOutcome.Rejected, result.Outcome);
        Assert.Contains("not available yet", result.Reason, StringComparison.Ordinal);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task The_registry_definition_refuses_every_proposed_change()
    {
        var client = HttpSettingsClient.Create(_endpoint, new StubHandler(HttpStatusCode.OK, _body));
        var snapshot = await client.ListAsync(TestContext.Current.CancellationToken);

        var evaluation = snapshot.Entries[0].Definition.Evaluate(snapshot.Actor, JsonElement.Parse("false"));

        Assert.Equal(SettingWriteOutcome.Rejected, evaluation.Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_non_200_answer_throws(HttpStatusCode status)
    {
        var client = HttpSettingsClient.Create(_endpoint, new StubHandler(status, "{}"));

        await Assert.ThrowsAsync<HttpRequestException>(async () => await client.ListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_pane_lists_the_items_and_shows_a_refusal_on_save()
    {
        var client = HttpSettingsClient.Create(_endpoint, new StubHandler(HttpStatusCode.OK, _body));
        var pane = new SettingsPaneViewModel(new PaneDescriptor(PaneKinds.Settings, "Settings", string.Empty, JsonElement.Parse("{}")), client);

        await pane.LoadAsync(TestContext.Current.CancellationToken);

        Assert.True(pane.IsConnected);
        Assert.Equal(4, pane.Rows.Count);
        var flag = pane.Rows.Single(r => r.Name == "host.flag");
        Assert.Equal("true", flag.CurrentText);
        flag.Draft = "false";
        Assert.False(flag.CanSave);
        Assert.Contains("not available yet", flag.Error, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task The_headless_view_lists_the_items_from_the_http_client()
    {
        var client = HttpSettingsClient.Create(_endpoint, new StubHandler(HttpStatusCode.OK, _body));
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

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Method = request.Method;
            Path = request.RequestUri?.AbsolutePath;
            Authorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
