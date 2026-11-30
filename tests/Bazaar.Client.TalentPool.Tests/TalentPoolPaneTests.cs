using System.Net.Http;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Approvals;
using Bazaar.Client.Approvals;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.TalentPool;
using Bazaar.Client.TalentPool.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.TalentPool.Tests;

/// <summary>The Talent Pool pane: it registers, shows its not-connected state, lists the waiting grants as cards, and says when it cannot list.</summary>
public sealed class TalentPoolPaneTests
{
    private static readonly string[] _tools = ["shell", "browser"];

    private static PaneDescriptor Descriptor() => new(PaneKinds.TalentPool, "Talent pool", "", JsonElement.Parse("{}"));

    private static ToolGrantGate Gate() => new(new FakeBiometric(), new FakeSigner(), new FakeSender(), Guid.NewGuid());

    private static ToolGrantCard Card() => new("code-reviewer", 1, "Code Reviewer", _tools);

    private static Window Show(Control content)
    {
        var window = new Window { Width = 400, Height = 900, Content = content };
        window.Show();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return window;
    }

    /// <summary>The view the pane's registry builds for the view model, so the test exercises the registration as well.</summary>
    private static StackPanel ViewOf(TalentPoolPaneViewModel pane)
    {
        var registry = PaneRegistry.Compose([new TalentPoolPaneModule()]);
        Assert.True(registry.TryBuildView(pane, out var view));
        return Assert.IsType<StackPanel>(view);
    }


    [Fact]
    public void The_module_registers_the_pane_and_shows_not_connected_without_a_source_or_gate()
    {
        var registry = PaneRegistry.Compose([new TalentPoolPaneModule()]);

        Assert.True(registry.Contains(PaneKinds.TalentPool));
        var pane = Assert.IsType<TalentPoolPaneViewModel>(registry.Create(Descriptor()));
        Assert.False(pane.IsConnected);
        Assert.Equal(TalentPoolPaneViewModel.NotConnectedText, pane.Notice);
        Assert.Empty(pane.Cards);
    }

    [Fact]
    public void The_module_contributes_the_talent_command()
    {
        var command = Assert.Single(TalentPoolPaneModule.Commands);
        Assert.Equal("nav.talent", command.Id);
        Assert.Equal(PaneKinds.TalentPool, new TalentPoolPaneModule().Id);
    }

    [Fact]
    public async Task Loading_without_a_gate_changes_nothing()
    {
        var pane = new TalentPoolPaneViewModel(Descriptor(), new FakeSource([Card()]), gate: null);

        await pane.LoadAsync(TestContext.Current.CancellationToken);

        Assert.False(pane.IsConnected);
        Assert.Empty(pane.Cards);
        Assert.Equal(TalentPoolPaneViewModel.NotConnectedText, pane.Notice);
    }

    [Fact]
    public async Task Lists_each_waiting_grant_as_a_card_with_its_exact_tools()
    {
        var pane = new TalentPoolPaneViewModel(Descriptor(), new FakeSource([Card()]), Gate());

        await pane.LoadAsync(TestContext.Current.CancellationToken);

        Assert.True(pane.IsConnected);
        var card = Assert.Single(pane.Cards);
        Assert.Equal("Grant tools to Code Reviewer (version 1)", card.Title);
        Assert.Equal(_tools, card.Tools);
        Assert.Equal("", pane.Notice);
    }

    [Fact]
    public async Task Says_so_when_no_grant_waits_for_the_owner()
    {
        var pane = new TalentPoolPaneViewModel(Descriptor(), new FakeSource([]), Gate());

        await pane.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Empty(pane.Cards);
        Assert.Equal(TalentPoolPaneViewModel.EmptyText, pane.Notice);
    }

    [Fact]
    public async Task A_failed_list_shows_its_notice_and_leaves_no_card_to_approve()
    {
        var pane = new TalentPoolPaneViewModel(Descriptor(), new FakeSource(failure: new HttpRequestException("server down")), Gate());

        await pane.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Empty(pane.Cards);
        Assert.Equal(TalentPoolPaneViewModel.ListFailedText, pane.Notice);
    }

    [AvaloniaFact]
    public void The_view_shows_the_not_connected_notice_and_no_card()
    {
        var pane = new TalentPoolPaneViewModel(Descriptor(), source: null, gate: null);

        var window = Show(ViewOf(pane));

        Assert.Equal(TalentPoolPaneViewModel.NotConnectedText, window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "TalentPoolNotice").Text);
        Assert.Empty(window.GetVisualDescendants().OfType<ToolGrantCardView>());
    }

    [AvaloniaFact]
    public async Task The_view_shows_one_approval_card_per_waiting_grant()
    {
        var pane = new TalentPoolPaneViewModel(Descriptor(), new FakeSource([Card()]), Gate());
        await pane.LoadAsync(TestContext.Current.CancellationToken);

        var window = Show(ViewOf(pane));

        Assert.Single(window.GetVisualDescendants().OfType<ToolGrantCardView>());
        Assert.Equal("Approve tools", window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "ApproveButton").Content);
    }

    /// <summary>A biometric prompt that the cards never reach in these tests: nothing here approves.</summary>
    private sealed class FakeBiometric : IBiometricPrompt
    {
        public ValueTask<BiometricOutcome> AuthenticateAsync(BiometricRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(BiometricOutcome.Cancelled);
    }

    private sealed class FakeSigner : IDeviceApprovalSigner
    {
        public string DeviceId => "test-device";

        public ValueTask<byte[]> SignAsync(ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new byte[64]);
    }

    private sealed class FakeSender : IToolGrantSender
    {
        public ValueTask SendAsync(string templateId, int version, OwnerPayload payload, byte[] signature, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
    }

    /// <summary>Lists the given cards, or fails with the given exception.</summary>
    private sealed class FakeSource(IReadOnlyList<ToolGrantCard>? cards = null, Exception? failure = null) : IPendingToolGrantSource
    {
        public ValueTask<IReadOnlyList<ToolGrantCard>> ListPendingAsync(CancellationToken cancellationToken) =>
            failure is null
                ? ValueTask.FromResult(cards ?? [])
                : ValueTask.FromException<IReadOnlyList<ToolGrantCard>>(failure);
    }
}
