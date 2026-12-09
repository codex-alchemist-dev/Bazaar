using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Souls;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Souls.Tests;

/// <summary>The Souls pane: it names its agent from the model, reads the profile card, and says what it cannot show.</summary>
public sealed class SoulsPaneTests
{
    private static readonly Guid _agent = Guid.Parse("7a1c2e4f-0000-4000-8000-00000000a001");
    private static readonly Guid _soul = Guid.Parse("7a1c2e4f-0000-4000-8000-00000000b001");

    private const string _profileJson =
        """{"soul_id":"7a1c2e4f-0000-4000-8000-00000000b001","name":"Claude","role":"Developer","model_badge":"Haiku 5.5","versions":[{"version":1,"parent_version":null,"charter_sha256":"aa","preferences_json":"{}","content_sha256":"bb","author":"owner","reason":"first","decision_ref":null,"created_at":"2026-11-22T00:00:00+00:00"}]}""";

    private static PaneDescriptor Descriptor(string model) => new(PaneKinds.Souls, "Soul profiles", "", JsonElement.Parse(model));

    private static PaneDescriptor DescriptorForAgent() => Descriptor($$"""{"agentId":"{{_agent}}"}""");

    private static HttpSoulProfileClient Client(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://server.test/") }, () => Task.FromResult<string?>("tok"));

    private static HttpSoulProfileClient Answering(HttpStatusCode status, string? body = null) =>
        Client(new Replies(_ => new HttpResponseMessage(status)
        {
            Content = body is null ? null : new StringContent(body, Encoding.UTF8, "application/json"),
        }));

    private static Window Show(Control content)
    {
        var window = new Window { Width = 400, Height = 900, Content = content };
        window.Show();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return window;
    }

    [Fact]
    public void The_module_registers_the_pane_and_names_its_command()
    {
        var registry = PaneRegistry.Compose([new SoulsPaneModule()]);

        Assert.True(registry.Contains(PaneKinds.Souls));
        Assert.Equal("nav.souls", Assert.Single(SoulsPaneModule.Commands).Id);
    }

    [Fact]
    public void Without_a_client_the_pane_says_it_is_not_connected_and_still_reads_the_agent()
    {
        var registry = PaneRegistry.Compose([new SoulsPaneModule()]);

        var pane = Assert.IsType<SoulsPaneViewModel>(registry.Create(DescriptorForAgent()));

        Assert.Equal(SoulsPaneViewModel.NotConnectedText, pane.Notice);
        Assert.Equal(_agent, pane.AgentId);
        Assert.Null(pane.Profile);
    }

    [Fact]
    public void Without_an_agent_in_the_model_the_pane_asks_for_one()
    {
        var pane = new SoulsPaneViewModel(Descriptor("{}"), Answering(HttpStatusCode.OK, _profileJson));

        Assert.Null(pane.AgentId);
        Assert.Equal(SoulsPaneViewModel.NoAgentText, pane.Notice);
    }

    [Fact]
    public async Task A_known_agent_shows_its_profile_card()
    {
        var pane = new SoulsPaneViewModel(DescriptorForAgent(), Answering(HttpStatusCode.OK, _profileJson));

        await pane.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal("", pane.Notice);
        Assert.NotNull(pane.Profile);
        Assert.Equal("Claude", pane.Profile.Name);
        Assert.Equal(_soul, pane.Profile.SoulId);
        Assert.Equal(1, pane.Profile.CurrentVersion);
    }

    [Fact]
    public async Task An_agent_without_a_profile_says_so()
    {
        var pane = new SoulsPaneViewModel(DescriptorForAgent(), Answering(HttpStatusCode.NotFound));

        await pane.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Null(pane.Profile);
        Assert.Equal(SoulsPaneViewModel.NoProfileText, pane.Notice);
    }

    [Fact]
    public async Task An_unreachable_server_shows_its_notice_and_no_card()
    {
        var pane = new SoulsPaneViewModel(DescriptorForAgent(), Client(new Unreachable()));

        await pane.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Null(pane.Profile);
        Assert.Equal(SoulsPaneViewModel.LoadFailedText, pane.Notice);
    }

    [AvaloniaFact]
    public void The_view_shows_the_not_connected_notice()
    {
        var registry = PaneRegistry.Compose([new SoulsPaneModule()]);
        var pane = Assert.IsType<SoulsPaneViewModel>(registry.Create(DescriptorForAgent()));
        Assert.True(registry.TryBuildView(pane, out var view));

        var window = Show(Assert.IsAssignableFrom<Control>(view));

        Assert.Equal(SoulsPaneViewModel.NotConnectedText, window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "SoulsNotice").Text);
        Assert.Empty(window.GetVisualDescendants().OfType<SoulProfileView>());
    }

    [AvaloniaFact]
    public async Task The_view_shows_the_profile_card_once_it_loads()
    {
        var registry = PaneRegistry.Compose([new SoulsPaneModule()], new PaneModuleContext().With(Answering(HttpStatusCode.OK, _profileJson)));
        var pane = Assert.IsType<SoulsPaneViewModel>(registry.Create(DescriptorForAgent()));
        await pane.LoadAsync(TestContext.Current.CancellationToken);
        Assert.True(registry.TryBuildView(pane, out var view));

        var window = Show(Assert.IsAssignableFrom<Control>(view));

        var card = Assert.Single(window.GetVisualDescendants().OfType<SoulProfileView>());
        Assert.Equal("Claude", Assert.IsType<SoulProfileViewModel>(card.DataContext).Name);
    }

    /// <summary>Answers each request with the given reply.</summary>
    private sealed class Replies(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));
    }

    /// <summary>Fails every request the way a server that cannot be reached does.</summary>
    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("server down"));
    }
}
