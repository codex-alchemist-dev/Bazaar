using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Materials;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.PhoneCoach;
using Bazaar.Client.PhoneCoach.Avalonia;
using Bazaar.Client.RyuseiFuda.Phone;
using Bazaar.Client.Settings;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;

namespace Bazaar.Client.Mobile.Tests;

/// <summary>
/// Doc 101 section 6.1 on the folded phone shell as the Android head composes it (chat, board and a placeholder page, the strip, the peek
/// edges, the radial and the coach), with the real bundled themes: every phone control is at least 48 dp (doc 93 Targets), phone views
/// read the phone type tokens, the strip and the radial are translucent chrome that turns opaque when transparency is reduced, and the
/// shell title is in the heading family. The frames (412×915, Void and Paper) are saved when <c>BAZAAR_SCREENSHOT_DIR</c> is set.
/// </summary>
public class PhoneSpecTests
{
    private const string _chatKind = "bazaar.gc";
    private const string _boardKind = "bazaar.kanban";
    private const string _ideasKind = "bazaar.ideas";
    private static readonly GestureOptions _fastHold = new() { HoldTime = TimeSpan.FromMilliseconds(5) };
    private static readonly Guid _ada = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid _charles = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid _you = Guid.Parse("00000000-0000-0000-0000-000000000003");
    private static readonly Guid _gc = Guid.Parse("00000000-0000-0000-0000-0000000000cc");
    private static readonly Guid _editedId = Guid.Parse("00000000-0000-0000-0000-0000000000e4");
    private static readonly DateTimeOffset _now = new(2026, 12, 12, 10, 30, 0, TimeSpan.Zero);

    private static IBrush Token(string key) => (IBrush)Application.Current!.FindResource(key)!;

    private static Color TokenColour(string token) => ((ISolidColorBrush)Token("Bazaar.brush." + token)).Color;

    private static double TokenNumber(string token) => (double)Application.Current!.FindResource("Bazaar." + token)!;

    private static (Window Window, PhoneShell Shell) Show(string theme, bool coach = false)
    {
        ThemedFrames.Apply(theme);
        var registry = new PaneRegistry();
        foreach (var kind in new[] { _chatKind, _boardKind, _ideasKind })
        {
            registry.Register(kind, d => new GenericPaneViewModel(d));
        }

        IClientSettings? settings = coach ? new ClientSettingsStore(CoachController.Definitions, null) : null;
        var shell = new PhoneShell(
            registry,
            paneBody: Body,
            gestures: _fastHold,
            settings: settings,
            pageTitle: kinds => kinds[0] switch { _chatKind => "General", _boardKind => "Board", _ => "Ideas" });
        var window = new Window { Width = 412, Height = 915, Content = shell };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.base");
        window.Show();
        Flush();
        return (window, shell);
    }

    private static Control? Body(string kind) => kind switch
    {
        _chatKind => new ChatView { DataContext = SampleChat() },
        _boardKind => Board(),
        _ => null,
    };

    private static ScrollViewer Board()
    {
        var project = Guid.Parse("00000000-0000-0000-0000-0000000000aa");
        var pane = new KanbanPhonePaneViewModel(new SampleBoard(project), project);
        pane.LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
        return KanbanPhonePaneView.Create(pane);
    }

    private static void Flush()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    // Every control a finger can press on screen: buttons (and their subclasses), toggles and inputs, the chat's tap targets (the message
    // avatar and the "edited" caption) and its mention rows. A scroll bar's own line and page buttons are left out: on touch the bar is a
    // thin auto-hiding position indicator and the content itself is what the finger drags.
    private static List<Control> Targets(Visual root) =>
    [
        .. root.GetVisualDescendants().OfType<Control>()
            .Where(c => (c is Button or ToggleButton or TextBox or ChatTouchTarget || c.Classes.Contains("mention-row"))
                && c.IsEffectivelyVisible && c.FindAncestorOfType<ScrollBar>() is null),
    ];

    private static void AssertTargets(Visual root, string where)
    {
        var targets = Targets(root);
        Assert.NotEmpty(targets);
        Assert.All(targets, c => Assert.True(
            c.Bounds.Height >= ThemeVisuals.PhoneMinTarget && c.Bounds.Width >= ThemeVisuals.PhoneMinTarget,
            $"{where}: {c.GetType().Name} '{Describe(c)}' is {c.Bounds.Width:0.#}x{c.Bounds.Height:0.#}, under 48 dp."));
    }

    private static string Describe(Control c) => c switch
    {
        ContentControl { Content: string text } => text,
        ContentControl { Content: TextBlock { Text: var text } } => text ?? "",
        _ => c.Name ?? "",
    };

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void Every_control_on_the_strip_board_and_coach_is_at_least_48_dp(string theme)
    {
        var (window, shell) = Show(theme, coach: true);

        // The coach is up on first run: its Skip and Next, over the strip and the first page.
        Assert.NotNull(shell.Coach);
        AssertTargets(window.GetVisualDescendants().OfType<CoachOverlay>().Single(), "coach");
        shell.Coach!.Dismiss();
        Flush();

        AssertTargets(shell.Strip, "strip");
        // The chat page is the first page: the draft, the send button (and an attach button when a presenter adds one), each message
        // avatar and the "edited" caption.
        var chat = shell.CurrentScreenView.GetVisualDescendants().OfType<ChatView>().Single();
        var chatTargets = Targets(chat);
        Assert.Contains(chatTargets, c => c is TextBox);
        Assert.Contains(chatTargets, c => c is ChatTouchTarget { Child: ChatAvatar });
        Assert.Contains(chatTargets, c => c is ChatTouchTarget { Child: TextBlock { Text: ChatMessageText.EditedWord } });
        AssertTargets(chat, "chat");

        // The mention rows an @ offers.
        var vm = (ChatViewModel)chat.DataContext!;
        vm.Draft = "@";
        Flush();
        Assert.Contains(Targets(chat), c => c.Classes.Contains("mention-row"));
        AssertTargets(chat, "chat with mentions");
        vm.Draft = string.Empty;
        Flush();

        // The edit history of the edited message, over the chat: its close button.
        var sheet = chat.ShowVersions(vm.Lines.Single(l => l.Edited));
        sheet.ShowHistory(SampleHistory(), _now, TimeZoneInfo.Utc);
        Flush();
        Assert.Contains(Targets(sheet), c => c is Button);
        AssertTargets(sheet, "versions sheet");
        sheet.Close();
        Flush();
        shell.ShowPane(_boardKind);
        Flush();
        AssertTargets(shell.CurrentScreenView, "board");
        window.Close();
    }

    [AvaloniaFact]
    public void Every_radial_disc_is_at_least_48_dp()
    {
        var (window, shell) = Show("void");

        var discs = shell.Gestures.Radial.Children.OfType<Border>().ToList();

        Assert.Equal(AndroidSettings.DefaultRadialSectors.Count + 1, discs.Count);
        Assert.All(discs, d => Assert.True(d.Width >= ThemeVisuals.PhoneMinTarget && d.Height >= ThemeVisuals.PhoneMinTarget));
        window.Close();
    }

    [AvaloniaFact]
    public void The_radial_keeps_dictation_at_the_centre_and_the_doc_29_sectors()
    {
        Assert.Equal(["Reply", "Approvals", "Kanban", "Agents", "Annotate", "Sketch", "Start screen"], AndroidSettings.DefaultRadialSectors);
        var (window, shell) = Show("void");

        var labels = shell.Gestures.Radial.Children.OfType<Border>().Select(b => ((TextBlock)b.Child!).Text).ToList();

        Assert.Equal(RadialMenuView.CentreLabel, labels[0]);
        Assert.Equal("Dictate", RadialMenuView.CentreLabel);
        Assert.Equal(AndroidSettings.DefaultRadialSectors, labels.Skip(1));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void The_title_is_the_heading_family_at_the_phone_title_size(string theme)
    {
        var (window, shell) = Show(theme);

        var title = shell.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Bazaar");

        Assert.Equal(TokenNumber("font.size.phone.title"), title.FontSize);
        Assert.Same(Application.Current!.FindResource("Bazaar.font.family.heading"), title.FontFamily);
        window.Close();
    }

    [AvaloniaFact]
    public void Phone_text_reads_the_phone_type_tokens()
    {
        var (window, shell) = Show("graphite");
        shell.ShowPane(_boardKind);
        Flush();

        var names = shell.Strip.NameButtons.Select(b => (TextBlock)b.Content!).ToList();
        Assert.All(names, n => Assert.Equal(TokenNumber("font.size.phone.body"), n.FontSize));
        var radialLabel = (TextBlock)shell.Gestures.Radial.Children.OfType<Border>().First().Child!;
        Assert.Equal(TokenNumber("font.size.phone.body"), radialLabel.FontSize);
        var board = shell.CurrentScreenView.GetVisualDescendants().OfType<TextBlock>().ToList();
        var heading = board.First(t => t.Classes.Contains("column-title"));
        Assert.Equal(TokenNumber("font.size.phone.heading"), heading.FontSize);
        var cardTitle = board.First(t => t.Text == "Draft the onboarding tour copy");
        Assert.Equal(TokenNumber("font.size.phone.body"), cardTitle.FontSize);
        Assert.Equal(TokenNumber("font.lineheight.phone.body"), cardTitle.LineHeight);
        var move = shell.CurrentScreenView.GetVisualDescendants().OfType<Button>().First(b => b.Content is string s && s.StartsWith("To ", StringComparison.Ordinal));
        Assert.Equal(TokenNumber("font.size.phone.body"), move.FontSize);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void The_chat_page_reads_the_phone_type_tokens(string theme)
    {
        var (window, shell) = Show(theme);
        var chat = shell.CurrentScreenView.GetVisualDescendants().OfType<ChatView>().Single();
        var body = TokenNumber("font.size.phone.body");
        var small = TokenNumber("font.size.phone.small");

        Assert.True(chat.IsPhone);
        var rows = chat.GetVisualDescendants().OfType<ChatMessageRow>().ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, row =>
        {
            Assert.Equal(body, row.Body.FontSize);
            Assert.Equal(TokenNumber("font.lineheight.phone.body"), row.Body.LineHeight);
        });
        var header = rows.First(r => r.ShowsHeader);
        var texts = header.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t is not ChatMessageText).ToList();
        Assert.Equal(body, texts.Single(t => t.Text == "Charles").FontSize);
        Assert.Equal(small, texts.Single(t => t.Text == "09:12").FontSize);
        Assert.Equal(small, texts.Single(t => t.Text == "agent").FontSize);
        var draft = chat.GetVisualDescendants().OfType<TextBox>().Single();
        Assert.Equal(body, draft.FontSize);

        // Nothing on the page is set in a desktop ramp size.
        double[] desktop = [TokenNumber("font.size.body"), TokenNumber("font.size.caption"), TokenNumber("font.size.label"), TokenNumber("font.size.mono")];
        var chatTexts = chat.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)).ToList();
        Assert.All(chatTexts, t => Assert.True(
            t.FontSize == body || t.FontSize == small || !desktop.Contains(t.FontSize),
            $"'{t.Text}' is {t.FontSize}, a desktop size."));
        window.Close();
    }

    [AvaloniaFact]
    public void The_phone_composer_has_no_key_hints()
    {
        var (window, shell) = Show("void");
        var chat = shell.CurrentScreenView.GetVisualDescendants().OfType<ChatView>().Single();
        var draft = chat.GetVisualDescendants().OfType<TextBox>().Single();
        var send = chat.GetVisualDescendants().OfType<Button>().Single(b => AutomationName(b) == "Send message");

        Assert.Equal(ChatView.PhonePlaceholder, draft.PlaceholderText);
        Assert.Equal("Message", chat.Placeholder);
        Assert.Null(ToolTip.GetTip(send));

        // Writing does not switch to the desktop key hints either.
        draft.Focus();
        Flush();
        Assert.Equal(ChatView.PhonePlaceholder, draft.PlaceholderText);
        var words = chat.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").Append(draft.PlaceholderText ?? "");
        Assert.DoesNotContain(words, w => w.Contains("Press i", StringComparison.Ordinal) || w.Contains("Enter", StringComparison.Ordinal));
        window.Close();
    }

    private static string? AutomationName(Control control) => Avalonia.Automation.AutomationProperties.GetName(control);

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public void The_strip_and_the_radial_are_tinted_translucent_chrome(string theme)
    {
        var (window, shell) = Show(theme);
        var opacity = TokenNumber("material.opacity");

        var strip = Assert.IsType<ISolidColorBrush>(shell.Strip.Background, exactMatch: false);
        Assert.Equal(((ISolidColorBrush)Token(PhoneCoachOptions.StripSurfaceToken)).Color, strip.Color);
        Assert.Equal(TokenColour("material.tint"), strip.Color);
        Assert.Equal(opacity, strip.Opacity);
        Assert.True(opacity < 1);

        var disc = Assert.IsType<ISolidColorBrush>(shell.Gestures.Radial.Children.OfType<Border>().Last().Background, exactMatch: false);
        Assert.Equal(TokenColour("material.tint"), disc.Color);
        Assert.Equal(opacity, disc.Opacity);
        window.Close();
    }

    [AvaloniaFact]
    public void Reduced_transparency_makes_the_strip_and_the_radial_opaque_and_back()
    {
        var (window, shell) = Show("void");

        PhoneMaterial.SetOpaque(shell, true);

        var strip = (ISolidColorBrush)shell.Strip.Background!;
        Assert.Equal(TokenColour("material.fallback.chrome"), strip.Color);
        Assert.Equal(1, strip.Opacity);
        var disc = (ISolidColorBrush)shell.Gestures.Radial.Children.OfType<Border>().Last().Background!;
        Assert.Equal(TokenColour("material.fallback.sheet"), disc.Color);
        Assert.Equal(1, disc.Opacity);

        PhoneMaterial.SetOpaque(shell, false);
        Assert.Equal(TokenNumber("material.opacity"), shell.Strip.Background!.Opacity);
        window.Close();
    }

    [AvaloniaFact]
    public void The_material_policy_decides_each_surface()
    {
        var (window, shell) = Show("void");
        var opacity = TokenNumber("material.opacity");
        var disc = shell.Gestures.Radial.Children.OfType<Border>().Last();

        // Battery saver or a frame-budget miss can drop one surface first; each follows its own decision.
        shell.ApplyMaterials(new Policy(MaterialSurface.Strip));
        Assert.Equal(1, shell.Strip.Background!.Opacity);
        Assert.Equal(opacity, disc.Background!.Opacity);

        shell.ApplyMaterials(new Policy(MaterialSurface.Strip, MaterialSurface.Overlay, MaterialSurface.Sheet));
        Assert.Equal(TokenColour("material.fallback.sheet"), ((ISolidColorBrush)disc.Background!).Color);
        Assert.Equal(1, disc.Background!.Opacity);

        shell.ApplyMaterials(new Policy());
        Assert.Equal(opacity, shell.Strip.Background!.Opacity);
        Assert.Equal(opacity, disc.Background!.Opacity);
        window.Close();
    }

    [AvaloniaFact]
    public void A_folded_page_gives_its_one_pane_the_full_width()
    {
        var (window, shell) = Show("void");

        var chat = shell.Gestures.GetVisualDescendants().OfType<ChatView>().Single();
        var card = chat.FindAncestorOfType<Border>()!;
        var page = card.FindAncestorOfType<Grid>()!;

        // The card spans the page less its margins, not half of it.
        Assert.Single(page.ColumnDefinitions);
        Assert.True(card.Bounds.Width > page.Bounds.Width * 0.8, $"The pane card is {card.Bounds.Width:0} wide on a {page.Bounds.Width:0} page.");
        Assert.NotEmpty(chat.GetVisualDescendants().OfType<ChatMessageRow>());
        window.Close();
    }

    [AvaloniaFact]
    public void The_message_list_stays_opaque()
    {
        var (window, shell) = Show("void");

        // The chat page sits on the shell's raised page surface, an opaque token; translucency is for chrome only (doc 93 Materials).
        var page = shell.CurrentScreenView.GetVisualDescendants().OfType<ChatView>().Single().FindAncestorOfType<Border>()!;
        var fill = Assert.IsType<ISolidColorBrush>(page.Background, exactMatch: false);
        Assert.Equal(1, fill.Opacity);
        Assert.Equal(255, fill.Color.A);
        window.Close();
    }

    [AvaloniaFact]
    public void A_live_theme_switch_retints_the_strip_and_the_aliases()
    {
        var (window, shell) = Show("void");
        Assert.Same(Token(PhoneCoachOptions.StripTextToken), ((TextBlock)shell.Strip.NameButtons[0].Content!).Foreground);

        ThemedFrames.Apply("paper");

        Assert.Equal(TokenColour("material.tint"), ((ISolidColorBrush)shell.Strip.Background!).Color);
        Assert.Same(Token(PhoneCoachOptions.StripTextToken), ((TextBlock)shell.Strip.NameButtons[0].Content!).Foreground);
        Assert.Equal(TokenColour("color.text.primary"), ((ISolidColorBrush)Token(PhoneCoachOptions.StripTextToken)).Color);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public async Task The_folded_shell_frame_with_the_radial_open_over_a_chat(string theme)
    {
        var (window, shell) = Show(theme);
        var origin = shell.Gestures.TranslatePoint(new Point(0, 0), window) ?? default;
        var press = new Point(origin.X + 206, origin.Y + 420);

        window.MouseDown(press, MouseButton.Left);
        await Task.Delay(60, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.True(shell.Gestures.IsRadialOpen);
        window.MouseMove(press + new Point(0, -100)); // straight up: the first sector
        Flush();

        Assert.Equal(AndroidSettings.DefaultRadialSectors[0], shell.Gestures.Radial.HighlightedSector);
        RadialMenuViewLayoutTests.AssertSeparateDiscsInside(shell.Gestures.Radial, window, $"folded shell, {theme}");
        ThemedFrames.Capture(window, $"phone-shell-radial-{theme}");
        window.MouseUp(press + new Point(0, -100), MouseButton.Left);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void The_folded_shell_frame_on_the_board(string theme)
    {
        var (window, shell) = Show(theme);
        shell.ShowPane(_boardKind);
        Flush();

        ThemedFrames.Capture(window, $"phone-shell-board-{theme}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void The_folded_shell_frame_on_the_chat(string theme)
    {
        var (window, _) = Show(theme);

        ThemedFrames.Capture(window, $"phone-shell-chat-{theme}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void The_folded_shell_frame_with_the_edit_history_open(string theme)
    {
        var (window, shell) = Show(theme);
        var chat = shell.CurrentScreenView.GetVisualDescendants().OfType<ChatView>().Single();

        var sheet = chat.ShowVersions(((ChatViewModel)chat.DataContext!).Lines.Single(l => l.Edited));
        sheet.ShowHistory(SampleHistory(), _now, TimeZoneInfo.Utc);
        Flush();
        ThemedFrames.Capture(window, $"phone-shell-chat-versions-{theme}");
        window.Close();
    }

    [AvaloniaFact]
    public void The_folded_shell_frame_with_the_coach()
    {
        var (window, _) = Show("void", coach: true);

        ThemedFrames.Capture(window, "phone-shell-coach-void");
        window.Close();
    }

    // The edit history of the edited message: the first wording, then the one shown now.
    private static MessageHistory SampleHistory() => new(_gc, _editedId,
    [
        new MessageVersion(1, "Sounds good. The board card is in Ready.", _now.AddMinutes(-70), _charles),
        new MessageVersion(2, "Sounds good. The board card is in Review.", _now.AddMinutes(-66), _charles),
    ]);

    // ChatView binds the concrete ChatViewModel (compiled bindings), so the frame uses a real one on a wire client that is never started.
    private static ChatViewModel SampleChat()
    {
        var client = new WireClient(new OfflineTransport(), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "phone-test", DeviceClass = "android", ClientBuild = "test" }, TimeProvider.System);
        // Two members an @ can offer.
        var roster = new ChatRosterDictionary();
        roster.Replace([new GcMemberItem(_charles, "Charles", "agent", "member"), new GcMemberItem(_ada, "Ada", "agent", "member")]);
        var vm = new ChatViewModel(new GcChatSession(client, new ChatConnectionSettings(new Uri("ws://h/ws"), "t", _gc, "You"),
            new ChatTimeline(new Dictionary<Guid, ChatMember>(), "You", TimeZoneInfo.Utc), roster));
        ChatLine[] lines =
        [
            new(1, _charles, "Charles", "09:12", "Morning. The staging deploy is ready; it needs your approval before it goes out.", false, false) { Role = "agent" },
            new(2, _ada, "Ada", "09:14", "I checked the migration. It runs in under a minute on the copy.", false, false) { Role = "agent" },
            new(3, _you, "You", "09:20", "Thanks. I will look at it after the stand-up.", false, true) { Role = "owner" },
            new(4, _charles, "Charles", "09:21", "Sounds good. The board card is in Review.", true, false) { Role = "agent", MessageId = _editedId },
        ];
        foreach (var line in lines)
        {
            vm.Lines.Add(line);
        }

        return vm;
    }

    // Opaque for the named surfaces, tinted for the rest.
    private sealed class Policy(params MaterialSurface[] opaque) : IMaterialPolicy
    {
        public MaterialDecision Resolve(MaterialSurface surface) => opaque.Contains(surface)
            ? new MaterialDecision(MaterialKind.Opaque, MaterialReason.ReduceTransparency)
            : new MaterialDecision(MaterialKind.Tinted, MaterialReason.Translucent);
    }

    private sealed class OfflineTransport : IWireTransportFactory
    {
        public ValueTask<IWireConnection> ConnectAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The frame chat never connects.");
    }

    private sealed class SampleBoard(Guid project) : IKanbanBoardClient
    {
        private static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:D12}");

        public Task<KanbanPhoneBoard> LoadAsync(Guid projectId, CancellationToken ct) => Task.FromResult(new KanbanPhoneBoard(project,
        [
            new KanbanPhoneCard(Id(1), "Draft the onboarding tour copy", "backlog", 1, [], []),
            new KanbanPhoneCard(Id(5), "Lane keys in the which-key sheet", "ready", 1, [], []),
            new KanbanPhoneCard(Id(9), "Move the vault index to pg_search", "in_progress", 1, [Id(909)], ["Postgres 18 image"]),
            new KanbanPhoneCard(Id(10), "Status bar connection label", "review", 1, [], []),
        ]));

        public Task<KanbanMoveResult> MoveAsync(Guid projectId, Guid cardId, string toState, long expectedRevision, CancellationToken ct) =>
            Task.FromResult<KanbanMoveResult>(new KanbanMoveResult.Applied(expectedRevision + 1));
    }
}
