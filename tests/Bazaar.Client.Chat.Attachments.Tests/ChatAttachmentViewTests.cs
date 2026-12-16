using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Attachments.Avalonia;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;

namespace Bazaar.Client.Chat.Attachments.Tests;

public class ChatAttachmentViewTests
{
    private static readonly Guid _gc = Guid.Parse("0196a6f0-0000-7000-8000-000000000001");
    private static readonly Guid _agent = Guid.Parse("0196a6f0-0000-7000-8000-000000000002");
    private static readonly Guid _card = Guid.Parse("6f0c1e7a-1111-4a5b-9c3d-000000000001");

    private sealed class NoTransport : IWireTransportFactory
    {
        public ValueTask<IWireConnection> ConnectAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("offline");
    }

    private sealed class Cards : IChatCardSource
    {
        public Task<IReadOnlyList<CardChoice>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CardChoice>>([new(_card, "Fix login", "ready"), new(Guid.NewGuid(), "Write docs", "backlog")]);
    }

    private sealed class Blobs : IChatBlobTransfer
    {
        public List<byte[]> Uploaded { get; } = [];

        public Task<string> UploadAsync(ReadOnlyMemory<byte> content, IProgress<long>? progress, CancellationToken cancellationToken)
        {
            Uploaded.Add(content.ToArray());
            progress?.Report(content.Length);
            return Task.FromResult("feed01");
        }

        public Task<byte[]?> DownloadAsync(string hash, long maxBytes, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(Png());
    }

    private sealed class Previews : IVaultDocPreviewSource
    {
        public Task<string?> PreviewAsync(string path, string? title, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(path == "projects/demo/objective.md" ? "Ship the demo by Friday." : null);
    }

    internal static byte[] Png()
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(8, 8));
        using var stream = new MemoryStream();
        bitmap.Save(stream, new PngBitmapEncoderOptions());
        return stream.ToArray();
    }

    private static (ChatViewModel Model, ChatView View, Window Window, ChatAttachmentPresenter Presenter, List<Uri> Opened, Blobs Blobs) Build(params WireEntryRef[] refs)
    {
        var timeline = new ChatTimeline(new Dictionary<Guid, ChatMember>(), "me", TimeZoneInfo.Utc);
        if (refs.Length > 0)
            timeline.Apply(new WireGcMessage(_gc, 1, 1, Guid.NewGuid(), _agent, "@Dom please review", DateTimeOffset.UnixEpoch, false, [], null, AuthorName: "Ada", AuthorModel: "Haiku 5.5", Refs: refs));
        var client = new WireClient(new NoTransport(), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "linux-test", DeviceClass = "linux", ClientBuild = "test", Jitter = () => 1.0 }, TimeProvider.System);
        var session = new GcChatSession(client, new ChatConnectionSettings(new Uri("ws://h/ws"), "t", _gc, "me"), timeline);
        var model = new ChatViewModel(session);
        var blobs = new Blobs();
        var presenter = new ChatAttachmentPresenter(new ChatAttachmentServices(new Cards(), blobs, new Previews()));
        var opened = new List<Uri>();
        presenter.OpenLink = (_, uri) => { opened.Add(uri); return Task.CompletedTask; };
        presenter.PickFile = (_, _) => Task.FromResult<PickedFile?>(new PickedFile("notes.txt", "hello"u8.ToArray(), "text/plain"));
        var view = (ChatView)new AttachmentsChatViewFactory(ChatViewFactory.Instance, presenter).Create(model);
        var window = new Window { Width = 900, Height = 600, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (model, view, window, presenter, opened, blobs);
    }

    private static async Task SettleAsync()
    {
        for (int i = 0; i < 10; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
    }

    [AvaloniaFact]
    public async Task A_message_draws_a_card_chip_a_pr_link_a_doc_preview_and_an_image()
    {
        var (_, view, window, _, opened, _) = Build(
            new WireEntryRef("blob", "ab12", """{"mediaType":"image/png","size":120}"""),
            new WireEntryRef("pr", "https://github.com/acme/app/pull/12", "{}"),
            new WireEntryRef("task", _card.ToString("D"), """{"title":"Fix login","state":"review"}"""),
            new WireEntryRef("vault_doc", "projects/demo/objective.md", """{"title":"Ship the demo"}"""),
            new WireEntryRef("blob", "cd34", """{"mediaType":"application/pdf","size":1300000,"name":"budget-q4.pdf"}"""));
        await SettleAsync();

        var strip = view.GetVisualDescendants().OfType<AttachmentStrip>().Single();
        Assert.Equal(["blob", "pr", "task", "vault_doc", "blob"], strip.Chips.Select(c => c.Attachment.Kind));
        Assert.True(strip.ThumbnailLoaded);
        var texts = strip.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Fix login", texts);
        Assert.Contains("budget-q4.pdf", texts);
        Assert.Contains("Review", texts);
        Assert.Contains("acme/app #12", texts);
        Assert.Contains("Ship the demo", texts);

        var prChip = strip.GetVisualDescendants().OfType<Button>().Single(b => global::Avalonia.Automation.AutomationProperties.GetName(b) == "Open acme/app #12");
        var point = prChip.TranslatePoint(new Point(prChip.Bounds.Width / 2, prChip.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, global::Avalonia.Input.MouseButton.Left);
        window.MouseUp(point, global::Avalonia.Input.MouseButton.Left);
        await SettleAsync();
        Assert.Equal("https://github.com/acme/app/pull/12", Assert.Single(opened).AbsoluteUri);

        var docChip = strip.GetVisualDescendants().OfType<Button>().Single(b => global::Avalonia.Automation.AutomationProperties.GetName(b) == "Preview Ship the demo");
        docChip.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await SettleAsync();
        Assert.Contains("Ship the demo by Friday.", docChip.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        Shot(window, "attachments-strip");
    }

    [AvaloniaFact]
    public async Task A_second_view_of_the_same_chat_takes_the_attach_button_and_tray_without_a_crash()
    {
        // The rail, ngc1 and topgc open a new chat view for a chat that may still be shown; the presenter keeps one button and tray per
        // draft, so the new view must take them from the old one (a control has one parent).
        var (model, _, window, presenter, _, _) = Build();
        var second = (ChatView)new AttachmentsChatViewFactory(ChatViewFactory.Instance, presenter).Create(model);
        window.Content = new StackPanel { Children = { new ContentControl { Content = window.Content is ChatView first ? Detach(window, first) : null }, second } };
        await SettleAsync();

        Assert.Single(second.GetVisualDescendants().OfType<Button>(), b => global::Avalonia.Automation.AutomationProperties.GetName(b) == "Attach");
    }

    private static ChatView Detach(Window window, ChatView view)
    {
        window.Content = null;
        return view;
    }

    [AvaloniaFact]
    public async Task The_owner_attaches_a_card_and_a_file_and_can_remove_one()
    {
        var (model, view, window, presenter, _, blobs) = Build();
        var attach = view.GetVisualDescendants().OfType<Button>().Single(b => global::Avalonia.Automation.AutomationProperties.GetName(b) == "Attach");
        var state = presenter.StateOf(model)!;

        attach.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.True(state.ChooserOpen);
        await state.OpenCardPickerAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.True(state.PickerOpen);
        state.Filter.Text = "login";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["Fix login"], state.VisibleCards.Select(c => c.Title));
        Shot(window, "attachments-card-picker");
        state.PickCard(state.VisibleCards[0]);

        await state.PickFileAsync();
        await SettleAsync();

        Assert.Equal(["task", "blob"], model.PendingAttachments.Select(a => a.Kind));
        Assert.Equal(_card.ToString("D"), model.PendingAttachments[0].Id);
        Assert.Equal(("feed01", "notes.txt"), (model.PendingAttachments[1].Id, model.PendingAttachments[1].Label));
        Assert.Equal("hello"u8.ToArray(), Assert.Single(blobs.Uploaded));
        Assert.False(model.IsUploading);
        Shot(window, "attachments-pending");

        var remove = view.GetVisualDescendants().OfType<Button>().Single(b => global::Avalonia.Automation.AutomationProperties.GetName(b) == "Remove Fix login");
        remove.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["blob"], model.PendingAttachments.Select(a => a.Kind));
    }

    [AvaloniaFact]
    public void Without_the_module_a_chat_shows_no_strip_and_no_attach_button()
    {
        var timeline = new ChatTimeline(new Dictionary<Guid, ChatMember>(), "me", TimeZoneInfo.Utc);
        timeline.Apply(new WireGcMessage(_gc, 1, 1, Guid.NewGuid(), _agent, "see", DateTimeOffset.UnixEpoch, false, [], null, Refs: [new WireEntryRef("pr", "https://x.example/a/b/pull/1", "{}")]));
        var client = new WireClient(new NoTransport(), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "linux-test", DeviceClass = "linux", ClientBuild = "test", Jitter = () => 1.0 }, TimeProvider.System);
        using var model = new ChatViewModel(new GcChatSession(client, new ChatConnectionSettings(new Uri("ws://h/ws"), "t", _gc, "me"), timeline));
        var window = new Window { Content = ChatViewFactory.Instance.Create(model) };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(window.GetVisualDescendants().OfType<AttachmentStrip>());
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => global::Avalonia.Automation.AutomationProperties.GetName(b) == "Attach");
    }

    private static void Shot(Window window, string name)
    {
        string? dir = Environment.GetEnvironmentVariable("BAZAAR_SCREENSHOT_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame();
        using var file = File.Create(Path.Combine(dir, name + ".png"));
        frame?.Save(file, new PngBitmapEncoderOptions());
    }
}
