using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Approvals.Phone;
using Bazaar.Client.DeviceEnrolment;
using Bazaar.Client.OwnerId;
using Bazaar.Client.OwnerId.Avalonia;
using Bazaar.Contracts.Approvals;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Approvals.Tests;

/// <summary>The phone's enrolment card on the approvals pane (doc 32 section 5b, doc 29 Approvals): shown while the phone has no key, drives the ceremony, and says in words how it ended.</summary>
public class PhoneEnrolmentHeadlessTests
{
    private sealed class NoApprovals : IPendingApprovalSource
    {
        public ValueTask<IReadOnlyList<ApprovalCardDto>> ListPendingAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<ApprovalCardDto>>([]);
    }

    private sealed class Store : IApprovalDeviceStore
    {
        public string? Owner { get; private set; }
        public string? Device { get; private set; }
        public string? LoadDeviceId() => Device;
        public bool Save(string ownerHumanId, string approvalDeviceId) { Owner = ownerHumanId; Device = approvalDeviceId; return true; }
    }

    private sealed class Ceremony(EnrolmentClientResult result, Store store, IEnrolmentSession session, TypedConsoleCodeStarter starter) : IDeviceEnrolmentClient
    {
        public string? CodeSeen { get; private set; }

        public Task<EnrolmentClientResult> EnrolAsync(CancellationToken cancellationToken = default)
        {
            CodeSeen = starter.GetAsync(session.DeviceId, [], cancellationToken).AsTask().Result?.ConsoleCode;
            return new RecordingEnrolmentClient(new Fixed(result), session, store).EnrolAsync(cancellationToken);
        }
    }

    private sealed class Fixed(EnrolmentClientResult result) : IDeviceEnrolmentClient
    {
        public Task<EnrolmentClientResult> EnrolAsync(CancellationToken cancellationToken = default) => Task.FromResult(result);
    }

    private sealed class Session : IEnrolmentSession
    {
        public Guid HumanId { get; } = Guid.Parse("0197a000-0000-7000-8000-000000000001");
        public Guid DeviceId { get; } = Guid.Parse("0197a000-0000-7000-8000-0000000000d1");
        public string DeviceClass => "android";
        public ValueTask<string> GetAccessTokenAsync(CancellationToken cancellationToken) => ValueTask.FromResult("t");
    }

    private static PaneDescriptor Descriptor() => new(PaneKinds.Approvals, ApprovalsPaneViewModel.DefaultTitle, string.Empty, System.Text.Json.JsonElement.Parse("{}"));

    private static (ApprovalsPaneViewModel Pane, EnrolDeviceViewModel Card, Store Store, Ceremony Ceremony, Window Window) Phone(EnrolmentClientResult result)
    {
        var store = new Store();
        var session = new Session();
        var starter = new TypedConsoleCodeStarter();
        var ceremony = new Ceremony(result, store, session, starter);
        var card = new EnrolDeviceViewModel(ceremony, starter);
        var pane = new ApprovalsPaneViewModel(Descriptor(), gate: null, new NoApprovals(), enrolment: card);
        var window = new Window { Width = 411, Height = 891, Content = new ApprovalsPaneView(pane) };
        window.Show();
        Flush(window);
        return (pane, card, store, ceremony, window);
    }

    private static void Flush(Window window)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Save(Window window, string name)
    {
        Flush(window);
        using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No frame.");
        if (Environment.GetEnvironmentVariable("BAZAAR_SCREENSHOT_DIR") is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            using var file = File.Create(Path.Combine(directory, name + ".png"));
            bitmap.Save(file, new PngBitmapEncoderOptions());
        }
    }

    [AvaloniaFact]
    public async Task A_phone_with_no_key_shows_the_enrolment_card_next_to_the_cannot_decide_notice()
    {
        var (pane, _, _, _, window) = Phone(new EnrolmentClientResult(EnrolmentClientOutcome.Enrolled, "enrolled"));
        await pane.RefreshAsync();
        Flush(window);

        Assert.True(pane.HasEnrolment);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "This phone has no approval key set up, so it cannot decide approvals.");
        Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), b => b.Name == "CodeInput");
        var enrol = Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Name == "EnrolButton");
        Assert.False(enrol.IsEffectivelyEnabled);
        Save(window, "phone-approvals-enrol-card");
    }

    [AvaloniaFact]
    public async Task Typing_the_console_code_and_tapping_enrol_stores_both_ids_and_the_card_turns_to_enrolled()
    {
        var (pane, card, store, ceremony, window) = Phone(new EnrolmentClientResult(EnrolmentClientOutcome.Enrolled, "enrolled"));
        await pane.RefreshAsync();

        window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "CodeInput").Text = "abcde-fghjk";
        Flush(window);
        var enrol = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "EnrolButton");
        Assert.True(enrol.IsEffectivelyEnabled);

        await card.EnrolAsync();
        Flush(window);

        Assert.Equal("ABCDEFGHJK", ceremony.CodeSeen);
        Assert.Equal("0197a000-0000-7000-8000-000000000001", store.Owner);
        Assert.Equal("0197a000-0000-7000-8000-0000000000d1", store.Device);
        Assert.True(card.IsEnrolled);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text is { } x && x.StartsWith("This phone is enrolled. Reopen the app", StringComparison.Ordinal));
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => b.Name == "EnrolButton" && b.IsEffectivelyVisible);
        Save(window, "phone-approvals-enrolled");
    }

    [AvaloniaFact]
    public async Task A_refused_code_says_so_in_words_and_stores_nothing()
    {
        var (pane, card, store, _, window) = Phone(new EnrolmentClientResult(EnrolmentClientOutcome.Refused, "starter_refused"));
        await pane.RefreshAsync();
        card.Code = "ABCDEFGHJK";

        await card.EnrolAsync();
        Flush(window);

        Assert.Null(store.Device);
        Assert.False(card.IsEnrolled);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text is { } x && x.StartsWith("That code was not accepted", StringComparison.Ordinal));
        Assert.True(card.CanEnrol);
        Save(window, "phone-approvals-enrol-refused");
    }
}
