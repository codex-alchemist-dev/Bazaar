using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Attachments.Avalonia;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Contracts.Wire.Codec;

namespace Bazaar.Client.Chat.Attachments.Tests;

/// <summary>
/// Frames of the revamped chat with the real bundled themes (doc 101 section 7 "Frames"; docs/design/100 section 4, Messages): a
/// realistic thread with two agents and a human, a grouped run, a date separator, a mention of the reader, a code span, an edited
/// message, attachments, reactions, the composer and one selected message, at 800×900. PNGs are written only when
/// <c>BAZAAR_SCREENSHOT_DIR</c> is set; the non-blank check always runs.
/// </summary>
public class ChatFramesTests
{
    private static readonly Guid _gc = Guid.Parse("0196a6f0-0000-7000-8000-000000000001");
    private static readonly Guid _charles = Guid.Parse("0196a6f0-0000-7000-8000-00000000000c");
    private static readonly Guid _mira = Guid.Parse("0196a6f0-0000-7000-8000-00000000000d");
    private static readonly Guid _dom = Guid.Parse("0196a6f0-0000-7000-8000-0000000000d0");
    private static readonly Guid _card = Guid.Parse("6f0c1e7a-1111-4a5b-9c3d-000000000001");
    private static readonly TimeSpan _cet = TimeSpan.FromHours(1);
    private static readonly DateTimeOffset _now = new(2026, 12, 12, 10, 30, 0, _cet);

    private sealed class NoTransport : IWireTransportFactory
    {
        public ValueTask<IWireConnection> ConnectAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("offline");
    }

    private sealed class Cards : IChatCardSource
    {
        public Task<IReadOnlyList<CardChoice>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CardChoice>>([]);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public void The_chat_thread_renders_in_each_theme(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var (window, view) = Show();

        var rows = window.GetVisualDescendants().OfType<ChatMessageRow>().Where(r => r.Line is not null).OrderBy(r => r.Line!.N).ToList();
        Assert.Equal(8, rows.Count);
        Assert.Equal([true, true, false, false, true, false, true, true], rows.Select(r => r.ShowsHeader));
        Assert.True(rows[3].ShowsSelectionBar);
        // Doc 100 section 4: the placeholder carries the key hints.
        Assert.Equal(ChatView.IdlePlaceholder, window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "DraftBox").PlaceholderText);
        Assert.Equal(2, view.GetVisualDescendants().OfType<AttachmentStrip>().Count());

        Frames.Save(window, "chat-" + themeName);
        window.Close();
    }

    [AvaloniaFact]
    public void The_composer_in_insert_mode_renders_with_the_strong_edge()
    {
        using var theme = new BundledTheme("void");
        var (window, view) = Show();
        view.Selection.Select(6);
        view.FocusComposer();
        var draft = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "DraftBox");
        draft.Text = "Thanks, merging now";
        Assert.True(((ChatViewModel)view.DataContext!).Attach(new ChatAttachment("task", _card.ToString("D")) { Label = "Composer well" }));
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Frames.Save(window, "chat-void-insert");
        window.Close();
    }

    private static (Window Window, ChatView View) Show()
    {
        var timeline = new ChatTimeline(new Dictionary<Guid, ChatMember>(), "Dom", TimeZoneInfo.Utc);
        var client = new WireClient(new NoTransport(), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "linux-test", DeviceClass = "linux", ClientBuild = "test", Jitter = () => 1.0 }, TimeProvider.System);
        var model = new ChatViewModel(new GcChatSession(client, new ChatConnectionSettings(new Uri("ws://h/ws"), "t", _gc, "Dom"), timeline));
        foreach (var line in Thread()) model.Lines.Add(line);
        var presenter = new ChatAttachmentPresenter(new ChatAttachmentServices(new Cards(), null, null));
        var view = (ChatView)new AttachmentsChatViewFactory(ChatViewFactory.Instance, presenter).Create(model);
        view.Clock = new FixedClock(_now);
        view.ChatTitle = "#general";
        // The chat is a pane: it sits on the surface step, flush.
        var pane = new Border { Child = view };
        ThemeBinding.BindBrush(pane, Border.BackgroundProperty, "color.background.surface");
        var window = new Window { Width = 800, Height = 900, Content = pane };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.base");
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        view.Selection.Select(3);
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        return (window, view);
    }

    private static IReadOnlyList<ChatLine> Thread() =>
    [
        Line(1, _mira, "Mira [agent]", "17:40", "Pushed the new token sheet for the chat revamp. Paper and Graphite both pass the contrast checks now.", day: -1) with
        {
            Role = "designer",
            Model = "Haiku 5.5",
            Cost = "$0.0011",
            Attachments = new ChatAttachmentList([new ChatAttachment("pr", "https://github.com/acme/bazaar/pull/2817", """{"title":"Token sheet v3"}""")]),
        },
        Line(2, _charles, "Charles [agent]", "09:12", "@Dom the composer fix is up for review.") with
        {
            Role = "engineer",
            Model = "Sonnet 5.5",
            Cost = "$0.0042",
            Presence = "working",
            Segments = new ChatTextRuns([new ChatTextSegment("@Dom", true), new ChatTextSegment(" the composer fix is up for review.", false)]),
        },
        Line(3, _charles, "Charles [agent]", "09:13", "It moves the draft into a sunken well and swaps the old `Send` label for an icon button, so the row reads calmer.") with { Role = "engineer" },
        Line(4, _charles, "Charles [agent]", "09:15", "Commit a1b2c3d, card attached.") with
        {
            Role = "engineer",
            Attachments = new ChatAttachmentList([new ChatAttachment("task", _card.ToString("D"), """{"title":"Composer well","state":"review"}""")]),
            Reactions = [new ChatReaction("👍", 2, true), new ChatReaction("🎉", 1, false)],
        },
        Line(5, _dom, "Dom", "09:31", "Looks right. @Mira can you check the paper contrast on the mention chips?", own: true) with
        {
            Role = "owner",
            Edited = true,
            Segments = new ChatTextRuns([new ChatTextSegment("Looks right. ", false), new ChatTextSegment("@Mira", true), new ChatTextSegment(" can you check the paper contrast on the mention chips?", false)]),
        },
        Line(6, _dom, "Dom", "09:32", "Merging after lunch.", own: true) with { Role = "owner" },
        Line(7, _mira, "Mira [agent]", "09:40", "Paper passes at 4.8:1 on the reader's chip. I'll post the frames.") with { Role = "designer", Model = "Haiku 5.5", Presence = "reviewing" },
        Line(8, _charles, "Charles [agent]", "10:02", "Rebased on the shell branch; CI is green.") with { Role = "engineer", Model = "Sonnet 5.5", Cost = "$0.0019" },
    ];

    private static ChatLine Line(long n, Guid author, string name, string time, string text, bool own = false, int day = 0)
    {
        var clock = TimeOnly.ParseExact(time, "HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        var at = new DateTimeOffset(_now.Date.AddDays(day) + clock.ToTimeSpan(), _cet);
        return new ChatLine(n, author, name, time, text, false, own) { At = at };
    }
}
