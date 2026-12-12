using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat;
using Bazaar.Client.Chat.Attachments.Avalonia;
using Bazaar.Client.Linux;
using Bazaar.Client.Linux.Updates;
using Bazaar.Client.RyuseiFuda.Board;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Npgsql;

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>
/// Chat attachments against a real host (docs/design/27, GC message pipeline items 6 and 7; docs/design/01 "Attachments"): in the Linux
/// shell the owner attaches a board card and a file (uploaded over <c>POST /blobs</c>) and sends; the host writes the message and its
/// <c>entry_ref</c> rows together, and the line comes back over the socket with a card chip and an image thumbnail. A second client posts a
/// PR link and a Vault doc, and the shell draws those chips live. Screens are saved as PNGs.
/// </summary>
public sealed class ChatAttachmentsAgainstRealServerTests(FreshCompanyFixture server) : IClassFixture<FreshCompanyFixture>
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task The_owner_attaches_a_card_and_a_file_and_sees_attachments_from_the_real_host()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        await server.PutAgentsOnShiftAsync(_ct);
        var (http, _, token) = await server.CreateCompanyAndSignInAsync("Attach Co", "Attach Owner", _ct);
        using var _ = http;
        var (project, gc) = await SeedBoardAsync(token);

        var state = Path.Combine(Path.GetTempPath(), "bazaar-attach-e2e-" + Guid.NewGuid().ToString("N"));
        var previousUrl = Environment.GetEnvironmentVariable("BAZAAR_SERVER_URL");
        var previousEndpoint = ClientServer.Current;
        Environment.SetEnvironmentVariable("BAZAAR_SERVER_URL", server.Origin + "/");
        ClientServer.Use(new ServerEndpoint(new Uri(server.Origin + "/")));
        ClientCredential.Use(() => token);
        var log = new List<string>();
        LinuxHead? head = null;
        try
        {
            LinuxTheme.ApplyAtStart([], _ => null, log.Add);
            var updates = UpdateHost.Create(_ => null, state, _ => { }, TimeProvider.System, action => action());
            head = LinuxHead.Create(new LinuxHeadOptions(null, new LinuxPaths(state), [], updates, state, "e2e", log.Add, project));
            head.Window.Width = 1500;
            head.Window.Height = 950;
            head.Window.Show();
            await WaitForAsync(() => Texts(head.Window).Any(t => t.Contains("General", StringComparison.OrdinalIgnoreCase)), () => "The chat rail never loaded.\n" + string.Join("\n", log));
            await WaitForAsync(() => ChatView(head.Window)?.AttachmentPresenter is not null, () => "The chat view has no attachment presenter.");

            var view = ChatView(head.Window)!;
            var presenter = (ChatAttachmentPresenter)view.AttachmentPresenter!;
            // The platform file picker needs a desktop; the test hands over a real PNG (a frame of this window) as the picked file.
            byte[] png = Frame(head.Window);
            presenter.PickFile = (_, _) => Task.FromResult<PickedFile?>(new PickedFile("shell.png", png, "image/png"));

            // Attach: the button opens the two choices, "Card" lists the board's cards, the filter narrows them, a pick becomes a chip.
            var attach = Named<Button>(head.Window, "Attach");
            attach.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Named<Button>(head.Window, "Attach a card").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitForAsync(() => head.Window.GetVisualDescendants().OfType<Button>().Any(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Card Write the design doc"), () => "The card picker never listed the board's cards.\nTexts: " + string.Join(" | ", Texts(head.Window)));
            Named<TextBox>(head.Window, "Card filter").Text = "write";
            Dispatcher.UIThread.RunJobs();
            Screenshots.Save(head.Window, "30-chat-attach-card-picker");
            Named<Button>(head.Window, "Card Write the design doc").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            // "File" uploads over the resumable blob routes; the chip appears when the upload is done.
            attach.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Named<Button>(head.Window, "Attach a file").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var model = (ChatViewModel)view.DataContext!;
            await WaitForAsync(() => model.PendingAttachments.Count == 2 && !model.IsUploading, () => "The upload never finished.\nTexts: " + string.Join(" | ", Texts(head.Window)) + "\nError: " + model.Error + "\nHost:\n" + server.HostOutput);
            var draft = head.Window.GetVisualDescendants().OfType<TextBox>().First(box => box.Name == "DraftBox");
            draft.Text = "Here is the card and a screenshot of the shell";
            Dispatcher.UIThread.RunJobs();
            Screenshots.Save(head.Window, "31-chat-attach-pending");

            head.Window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "SendButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitForAsync(
                () => head.Window.GetVisualDescendants().OfType<AttachmentStrip>().Any(s => s.ThumbnailLoaded && s.Chips.Any(c => c.Title == "Write the design doc")),
                () => "The sent message never showed its card chip and image.\nError: " + model.Error + "\nTexts: " + string.Join(" | ", Texts(head.Window)) + "\nHost:\n" + server.HostOutput);
            Assert.Empty(model.PendingAttachments);
            Assert.Null(model.Error);
            await Task.Delay(500);
            Dispatcher.UIThread.RunJobs();
            Screenshots.Save(head.Window, "32-chat-attachments-sent");

            // The host wrote both references with the message, in one transaction, with server-made snapshots.
            var rows = await RefRowsAsync(gc);
            Assert.Contains(rows, r => r.Kind == "task" && r.MediaType is null);
            Assert.Contains(rows, r => r.Kind == "blob" && r.MediaType == "image/png");

            // Another client (an agent-like poster on the same account) posts a PR link and a Vault doc; the shell draws them live.
            await PostWithRefsAsync(token, gc, "The PR is up and the objective is attached",
                [new WirePostRef("pr", "https://github.com/codex-alchemist-dev/Bazaar/pull/2795"), new WirePostRef("vault_doc", "projects/attach-co/objective.md")]);
            await WaitForAsync(
                () => head.Window.GetVisualDescendants().OfType<AttachmentStrip>().Any(s => s.Chips.Any(c => c.Title == "codex-alchemist-dev/Bazaar #2795")),
                () => "The PR chip never appeared.\nTexts: " + string.Join(" | ", Texts(head.Window)));
            var preview = head.Window.GetVisualDescendants().OfType<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Preview objective");
            preview.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitForAsync(() => Texts(head.Window).Any(t => t is "No preview" || (t.Length > 20 && preview.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == t))), () => "The Vault preview never answered.");
            await Task.Delay(500);
            Dispatcher.UIThread.RunJobs();
            Screenshots.Save(head.Window, "33-chat-attachments-pr-doc");

            Assert.DoesNotContain(log, line => line.Contains("failed", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (head is not null)
            {
                await head.DisposeAsync();
            }

            Environment.SetEnvironmentVariable("BAZAAR_SERVER_URL", previousUrl);
            ClientServer.Use(previousEndpoint);
            ClientCredential.Clear();
            try
            {
                Directory.Delete(state, recursive: true);
            }
            catch (IOException)
            {
                // A file still open on a slow runner is left behind in the temp folder.
            }
        }
    }

    private static ChatView? ChatView(Window window) => window.GetVisualDescendants().OfType<ChatView>().FirstOrDefault();

    private static T Named<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => Avalonia.Automation.AutomationProperties.GetName(c) == name);

    private static byte[] Frame(Window window)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No frame.");
        using var full = new MemoryStream();
        frame.Save(full, new PngBitmapEncoderOptions());
        full.Position = 0;
        using var decoded = new Bitmap(full);
        using var scaled = decoded.CreateScaledBitmap(new PixelSize(600, 380));
        using var stream = new MemoryStream();
        scaled.Save(stream, new PngBitmapEncoderOptions());
        return stream.ToArray();
    }

    private WireClient NewWire(string token, string device) => new(
        new WebSocketWireTransportFactory(server.SocketUri),
        new JsonWireCodec(),
        new InMemoryCursorStore(),
        new WireClientOptions { DeviceId = device, DeviceClass = "linux", ClientBuild = "e2e", Credential = token },
        TimeProvider.System);

    private async Task<(Guid Project, Guid Gc)> SeedBoardAsync(string token)
    {
        Guid gc;
        Guid owner;
        await using (var connection = await server.DataSource.OpenConnectionAsync(_ct))
        {
            gc = (Guid)(await Scalar(connection, "SELECT gc_id FROM gc ORDER BY created_at LIMIT 1"))!;
            owner = (Guid)(await Scalar(connection, "SELECT id FROM human WHERE role = 'owner'"))!;
            await using var insert = new NpgsqlCommand("INSERT INTO gc_message (gc_id, message_id, first_seq, author_id) VALUES ($1, $2, 9101, $3)", connection);
            insert.Parameters.Add(new NpgsqlParameter { Value = gc });
            insert.Parameters.Add(new NpgsqlParameter { Value = Guid.CreateVersion7() });
            insert.Parameters.Add(new NpgsqlParameter { Value = owner });
            await insert.ExecuteNonQueryAsync(_ct);
        }

        Guid message;
        await using (var connection = await server.DataSource.OpenConnectionAsync(_ct))
        {
            message = (Guid)(await Scalar(connection, "SELECT message_id FROM gc_message WHERE first_seq = 9101"))!;
        }

        var wire = NewWire(token, "e2e-attach-board");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        var run = wire.RunAsync(stop.Token);
        try
        {
            var client = new WireKanbanBoardCommandClient(wire);
            var project = Assert.IsType<CreateBoardResult.Applied>(await client.CreateBoardAsync("Attach board", null, _ct)).ProjectId;
            Assert.IsType<PinCardResult.Created>(await client.PinCardAsync(project, gc, message, "Write the design doc", _ct));
            return (project, gc);
        }
        finally
        {
            await stop.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
        }
    }

    private async Task PostWithRefsAsync(string token, Guid gc, string text, IReadOnlyList<WirePostRef> refs)
    {
        var wire = NewWire(token, "e2e-attach-poster");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        var run = wire.RunAsync(stop.Token);
        try
        {
            await wire.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(gc, text, null, null, null, refs), _ct);
        }
        finally
        {
            await stop.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
        }
    }

    private async Task<List<(string Kind, string? MediaType)>> RefRowsAsync(Guid gc)
    {
        var rows = new List<(string, string?)>();
        await using var connection = await server.DataSource.OpenConnectionAsync(_ct);
        await using var read = new NpgsqlCommand("SELECT ref_kind, media_type FROM entry_ref WHERE gc_id = $1", connection);
        read.Parameters.Add(new NpgsqlParameter { Value = gc });
        await using var reader = await read.ExecuteReaderAsync(_ct);
        while (await reader.ReadAsync(_ct))
        {
            rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        }

        return rows;
    }

    private static async Task<object?> Scalar(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(_ct);
    }

    private static IEnumerable<string> Texts(Control root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").Where(t => t.Length > 0);

    private static async Task WaitForAsync(Func<bool> condition, Func<string> failure)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
            {
                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail(failure());
    }
}
