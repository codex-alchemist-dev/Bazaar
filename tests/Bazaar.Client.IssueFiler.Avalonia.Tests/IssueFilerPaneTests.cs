using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.IssueFiler.Avalonia.Tests;

public sealed class IssueFilerPaneTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset _at = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class Port : IIssueFilerPort
    {
        public List<HoldInfo> Holds { get; set; } = [];

        public IssueFilerOutcome ListOutcome { get; set; } = IssueFilerOutcome.Ok;

        public IssueFilerOutcome DecideOutcome { get; set; } = IssueFilerOutcome.Filed;

        public List<string> Calls { get; } = [];

        public ValueTask<IssueFilerResult> ListHoldsAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(ListOutcome == IssueFilerOutcome.Ok ? new IssueFilerResult(IssueFilerOutcome.Ok, [.. Holds]) : new IssueFilerResult(ListOutcome));

        public ValueTask<IssueFilerResult> ApproveAsync(Guid holdId, CancellationToken cancellationToken)
        {
            Calls.Add("approve " + Short(holdId));
            return ValueTask.FromResult(new IssueFilerResult(DecideOutcome, Detail: "server note"));
        }

        public ValueTask<IssueFilerResult> RejectAsync(Guid holdId, CancellationToken cancellationToken)
        {
            Calls.Add("reject " + Short(holdId));
            return ValueTask.FromResult(new IssueFilerResult(IssueFilerOutcome.Rejected));
        }

        private static string Short(Guid id) => id.ToString("N")[..8];
    }

    private static Guid Id(int n) => new(n, 0, 0, new byte[8]);

    private static HoldInfo Hold(int n) =>
        new(Id(n), "Title " + n, "Body line one\nBody line two " + n, ["bug", "auto"], "crash", "install", "main", "consent_ask", _at, _at.AddDays(7));

    private static async Task<IssueFilerPaneViewModel> Load(Port port)
    {
        var pane = new IssueFilerPaneViewModel(port);
        await pane.RefreshAsync(_ct);
        return pane;
    }

    private static void Pump(Window window)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static Window Show(Control view)
    {
        var window = new Window { Width = 900, Height = 1200, Content = view };
        window.Show();
        Pump(window);
        return window;
    }

    private static T Find<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static bool Has(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name);

    private static void Click(Window window, string name)
    {
        Find<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(window);
    }

    [Fact]
    public async Task Without_a_port_nothing_is_decided()
    {
        var pane = new IssueFilerPaneViewModel(null);
        await pane.RefreshAsync(_ct);
        await pane.ApproveAsync(Hold(1), _ct);

        Assert.Equal(IssueFilerPaneState.NotConnected, pane.State);
        Assert.Equal("Issue Filer is not connected to this client.", pane.StatusText);
    }

    [Fact]
    public async Task A_404_on_the_list_route_means_the_module_is_not_installed()
    {
        var pane = await Load(new Port { ListOutcome = IssueFilerOutcome.NotFound });

        Assert.Equal(IssueFilerPaneState.NotInstalled, pane.State);
        Assert.Equal("Issue Filer is not installed on this server.", pane.StatusText);
        Assert.Empty(pane.Holds);
    }

    [Fact]
    public async Task Denied_and_unreachable_lists_are_shown_as_text()
    {
        Assert.Equal("The server did not let you review issue holds.", (await Load(new Port { ListOutcome = IssueFilerOutcome.Denied })).StatusText);
        Assert.Equal("Issue holds could not be reached. Try again.", (await Load(new Port { ListOutcome = IssueFilerOutcome.Unavailable })).StatusText);
    }

    [Theory]
    [InlineData(IssueFilerOutcome.Filed, true, "Filed: Title 1.")]
    [InlineData(IssueFilerOutcome.Adopted, true, "Adopted an issue that already existed")]
    [InlineData(IssueFilerOutcome.NotFound, true, "Not found: Title 1")]
    [InlineData(IssueFilerOutcome.Deferred, false, "Deferred: a rate cap stopped filing Title 1")]
    [InlineData(IssueFilerOutcome.Failed, false, "Failed: Title 1 was not filed")]
    [InlineData(IssueFilerOutcome.Denied, false, "Denied: you may not decide Title 1")]
    [InlineData(IssueFilerOutcome.Unavailable, false, "Unavailable:")]
    public async Task Every_approve_outcome_is_shown_in_words_and_only_a_settled_hold_leaves_the_list(IssueFilerOutcome outcome, bool leaves, string expectedStart)
    {
        var port = new Port { Holds = [Hold(1), Hold(2)], DecideOutcome = outcome };
        var pane = await Load(port);

        await pane.ApproveAsync(pane.Holds[0], _ct);

        Assert.Contains(expectedStart, pane.Note);
        Assert.Equal(leaves ? 1 : 2, pane.Holds.Count);
        Assert.Equal(["approve 00000001"], port.Calls);
    }

    [Fact]
    public async Task Reject_sends_nothing_to_the_sink_and_removes_the_hold()
    {
        var port = new Port { Holds = [Hold(1)] };
        var pane = await Load(port);

        await pane.RejectAsync(pane.Holds[0], _ct);

        Assert.Equal(["reject 00000001"], port.Calls);
        Assert.Empty(pane.Holds);
        Assert.Equal("Rejected: Title 1. Nothing was sent.", pane.Note);
    }

    [AvaloniaFact]
    public async Task A_hold_shows_the_exact_draft_and_every_fact_with_a_screen_reader_name()
    {
        var pane = await Load(new Port { Holds = [Hold(1)] });
        var window = Show(IssueFilerPaneView.Create(pane));
        var id = Id(1).ToString("N");

        Assert.Equal("Title 1", Find<TextBlock>(window, $"HoldTitle_{id}").Text);
        Assert.Equal("Body line one\nBody line two 1", Find<TextBlock>(window, $"HoldBody_{id}").Text);
        Assert.Equal("Labels: bug, auto", Find<TextBlock>(window, $"HoldLabels_{id}").Text);
        Assert.Equal("Signal kind: crash", Find<TextBlock>(window, $"HoldKind_{id}").Text);
        Assert.Equal("Scope: install main", Find<TextBlock>(window, $"HoldScope_{id}").Text);
        Assert.Equal("Waiting because: consent_ask", Find<TextBlock>(window, $"HoldReason_{id}").Text);
        Assert.Equal("Created: 2026-12-01 12:00 UTC", Find<TextBlock>(window, $"HoldCreated_{id}").Text);
        Assert.Equal("Expires: 2026-12-08 12:00 UTC", Find<TextBlock>(window, $"HoldExpires_{id}").Text);
        Assert.Equal(
            "Hold: Title 1. Signal kind crash. Scope install main. Waiting because consent_ask. Labels bug, auto. Created 2026-12-01 12:00 UTC. Expires 2026-12-08 12:00 UTC.",
            AutomationProperties.GetName(Find<Border>(window, $"Hold_{id}")));
        Assert.Equal("Approve Title 1; files the exact text shown", AutomationProperties.GetName(Find<Button>(window, $"Approve_{id}")));
        Assert.Equal("Reject Title 1; nothing is sent", AutomationProperties.GetName(Find<Button>(window, $"Reject_{id}")));
    }

    [AvaloniaFact]
    public async Task Nothing_is_focused_by_default_and_approve_is_not_the_default_button()
    {
        var pane = await Load(new Port { Holds = [Hold(1), Hold(2)] });
        var window = Show(IssueFilerPaneView.Create(pane));

        Assert.Null(window.FocusManager?.GetFocusedElement());
        Assert.All(window.GetVisualDescendants().OfType<Button>(), b => Assert.False(b.IsDefault));
        Assert.All(window.GetVisualDescendants().OfType<Button>(), b => Assert.Null(b.HotKey));
        Assert.Empty(window.KeyBindings);
    }

    [AvaloniaFact]
    public async Task Pressing_approve_decides_that_one_hold_and_the_outcome_is_visible_as_text()
    {
        var port = new Port { Holds = [Hold(1), Hold(2)], DecideOutcome = IssueFilerOutcome.Deferred };
        var pane = await Load(port);
        var window = Show(IssueFilerPaneView.Create(pane));

        Click(window, $"Approve_{Id(2):N}");
        await Task.Yield();
        Pump(window);

        Assert.Equal(["approve 00000002"], port.Calls);
        Assert.True(Has(window, $"Hold_{Id(2):N}"));
        Assert.StartsWith("Deferred:", Find<TextBlock>(window, "HoldsNote").Text);
    }

    [AvaloniaFact]
    public async Task Pressing_reject_removes_the_hold_from_the_list()
    {
        var port = new Port { Holds = [Hold(1), Hold(2)] };
        var pane = await Load(port);
        var window = Show(IssueFilerPaneView.Create(pane));

        Click(window, $"Reject_{Id(1):N}");
        await Task.Yield();
        Pump(window);

        Assert.False(Has(window, $"Hold_{Id(1):N}"));
        Assert.True(Has(window, $"Hold_{Id(2):N}"));
        Assert.Equal("1 issue on hold, waiting for a decision", Find<TextBlock>(window, "HoldsStatus").Text);
    }

    [AvaloniaFact]
    public async Task A_not_installed_module_shows_one_line_and_no_holds()
    {
        var pane = await Load(new Port { ListOutcome = IssueFilerOutcome.NotFound });
        var window = Show(IssueFilerPaneView.Create(pane));

        Assert.Equal("Issue Filer is not installed on this server.", Find<TextBlock>(window, "HoldsStatus").Text);
        Assert.False(Has(window, "HoldList"));
    }

    [Fact]
    public void The_module_is_optional_and_registers_the_pane_and_the_iholds_mnemonic()
    {
        var module = new IssueFilerPaneModule();
        var registry = new PaneRegistry();
        module.Register(registry, new PaneModuleContext().With<IIssueFilerPort>(new Port()));

        Assert.False(module.Manifest.EnabledByDefault);
        Assert.True(ModuleManifestValidator.Validate(module.Manifest).IsValid);
        Assert.Equal("bazaar.issue-filer-pane", module.Id);
        Assert.Equal("issue-filer-pane", IssueFilerPaneModule.ComponentId);
        Assert.Equal([PaneKinds.IssueFilerHolds], registry.Kinds);
        Assert.Equal(["iholds"], IssueFilerPaneModule.Commands.Select(c => c.Mnemonic));
        var pane = Assert.IsType<IssueFilerPaneViewModel>(registry.Create(new PaneDescriptor(PaneKinds.IssueFilerHolds, string.Empty, string.Empty, JsonElement.Parse("{}"))));
        Assert.True(registry.TryBuildView(pane, out var view));
        Assert.IsAssignableFrom<Control>(view);
    }
}
