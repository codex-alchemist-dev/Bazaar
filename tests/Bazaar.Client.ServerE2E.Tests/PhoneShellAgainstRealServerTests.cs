using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Approvals.Phone;
using Bazaar.Client.Chat;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;
using Bazaar.Client.Dashboard;
using Bazaar.Client.Gc;
using Bazaar.Client.Mobile;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Posture;
using Bazaar.Client.RyuseiFuda;
using Bazaar.Client.RyuseiFuda.Board;
using Bazaar.Client.RyuseiFuda.Phone;
using Bazaar.Contracts.Panes;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Npgsql;

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>
/// Doc 29 (Android development console): the phone shell the Android head composes (<see cref="PhoneShell"/>, the pane pager with the
/// chat-name strip and peek edges, the GC, board, dashboard and approvals bodies) driven headless against a real host made by the
/// create-company flow. The Android head itself needs the Android workload, so the test composes the same shared pieces the head does
/// (<c>App.axaml.cs</c> CreatePhoneShell and StartChat). The windows are saved as PNGs at phone sizes (folded 360x780, unfolded 900x780)
/// and a pane that renders blank fails the test. Not covered, because it needs a device: IME, fold events, push, biometric, dictation.
/// </summary>
public sealed class PhoneShellAgainstRealServerTests(FreshCompanyFixture server) : IClassFixture<FreshCompanyFixture>
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task The_phone_shell_shows_chat_board_dashboard_and_approvals_from_the_real_host()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        await server.PutAgentsOnShiftAsync(_ct);
        var (http, _, token) = await server.CreateCompanyAndSignInAsync("Phone Co", "Phone Owner", _ct);
        using var signedIn = http;

        var gc = await FirstGcAsync();
        var wire = new WireClient(
            new WebSocketWireTransportFactory(server.SocketUri),
            new JsonWireCodec(),
            new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-phone", DeviceClass = "android", ClientBuild = "e2e", Credential = token },
            TimeProvider.System);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        var run = wire.RunAsync(stop.Token);
        GcChatSession? chat = null;
        try
        {
            var project = await SeedBoardAsync(wire, gc);

            // The chat exactly as the Android head starts it (App.StartChat): one GC, the phone's own wire settings.
            chat = ChatConnection.Create(new ChatConnectionSettings(server.SocketUri, token, gc, "you"), new InMemoryCursorStore(), "android", "e2e");
            var model = new ChatViewModel(chat, action => Dispatcher.UIThread.Post(action));
            _ = chat.StartAsync();

            var board = new WireKanbanBoardClient(wire);
            var settings = new AndroidSettings();

            // The same pane list the Android distribution names first (board, dashboard, GC, approvals). The approvals pane gets no gate or
            // source here, as on a device with no enrolled approval key, so it says what is missing.
            PhoneShell Compose(bool withChatFactory)
            {
                var features = new PaneModuleContext().With<IChatViewModel>(model);
                if (withChatFactory)
                {
                    features = features.With<IChatViewFactory>(ChatViewFactory.Instance);
                }

                IPaneModule[] modules = [RyuseiFudaPanes.Board, new DashboardPaneModule(), new GcPaneModule(), new ApprovalsPaneModule()];
                var registry = Bazaar.Client.Core.Panes.FirstPartyPanes.CreateRegistry(modules, features: features);
                return new PhoneShell(
                    registry,
                    Bazaar.Client.Core.Panes.FirstPartyPanes.PhonePaneBodies(
                        kind => kind == PaneKinds.Kanban ? KanbanPhoneBody.Create(board, project) : null,
                        kind => RyuseiFudaPanes.PhoneBody(kind, registry),
                        kind => GcPaneModule.PhoneBody(kind, registry),
                        kind => ApprovalsPaneModule.PhoneBody(kind, registry)),
                    settings.Gestures,
                    settings.RadialSectors);
            }

            // First as the Android head composes it today: it passes the chat model and no chat view factory.
            var shell = Compose(withChatFactory: false);
            var window = new Window { Content = shell, Width = 360, Height = 780 };
            window.Show();
            shell.ApplyPosture(PostureState.Flat, HalfOpenLayoutPolicy.UnfoldedIfWide, 360);
            await Task.Delay(2500);
            Dispatcher.UIThread.RunJobs();
            Screenshots.Save(window, "phone-00-first-page-folded");

            for (var page = 0; page < shell.Pages.Count; page++)
            {
                shell.GoToPage(page);
                await Task.Delay(2000);
                Dispatcher.UIThread.RunJobs();
                Screenshots.Save(window, $"phone-{page + 1:00}-{string.Join("+", shell.Pages[page]).Replace("bazaar.", string.Empty)}-folded-as-shipped");
            }

            // Then with the chat view factory the desktop head supplies, to show what the phone's chat page would be.
            shell = Compose(withChatFactory: true);
            window.Content = shell;
            shell.ApplyPosture(PostureState.Flat, HalfOpenLayoutPolicy.UnfoldedIfWide, 360);
            Assert.True(shell.ShowPane(GcPaneViewModel.PaneKind));
            await Task.Delay(2500);
            Dispatcher.UIThread.RunJobs();
            Screenshots.Save(window, "phone-05-gc-with-chat-view-folded");
            var draft = window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.Name == "DraftBox");
            if (draft is not null)
            {
                draft.Text = "Hello from the phone";
                Dispatcher.UIThread.RunJobs();
                window.GetVisualDescendants().OfType<Button>().First(button => button.Name == "SendButton")
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await WaitForAsync(() => Texts(window).Any(t => t.Contains("Hello from the phone", StringComparison.Ordinal)), () => "The sent message never appeared on the phone.\nTexts: " + string.Join(" | ", Texts(window)) + "\nHost:\n" + server.HostOutput);
                Screenshots.Save(window, "phone-06-gc-after-send-folded");
            }

            // Unfolded: two panes side by side per page (doc 29 Layout).
            window.Width = 900;
            shell.ApplyPosture(PostureState.Flat, HalfOpenLayoutPolicy.UnfoldedIfWide, 900);
            for (var page = 0; page < shell.Pages.Count; page++)
            {
                shell.GoToPage(page);
                await Task.Delay(2000);
                Dispatcher.UIThread.RunJobs();
                Screenshots.Save(window, $"phone-unfolded-{page + 1:00}-{string.Join("+", shell.Pages[page]).Replace("bazaar.", string.Empty)}");
            }
        }
        finally
        {
            if (chat is not null)
            {
                await chat.DisposeAsync();
            }

            await stop.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
        }
    }

    private async Task<Guid> FirstGcAsync()
    {
        await using var connection = await server.DataSource.OpenConnectionAsync(_ct);
        await using var command = new NpgsqlCommand("SELECT gc_id FROM gc ORDER BY created_at LIMIT 1", connection);
        return (Guid)(await command.ExecuteScalarAsync(_ct))!;
    }

    private async Task<Guid> SeedBoardAsync(WireClient wire, Guid gc)
    {
        Guid owner;
        await using (var connection = await server.DataSource.OpenConnectionAsync(_ct))
        {
            await using var read = new NpgsqlCommand("SELECT id FROM human WHERE role = 'owner'", connection);
            owner = (Guid)(await read.ExecuteScalarAsync(_ct))!;
            foreach (var seq in new[] { 9001L, 9002L })
            {
                await using var insert = new NpgsqlCommand("INSERT INTO gc_message (gc_id, message_id, first_seq, author_id) VALUES ($1, $2, $3, $4)", connection);
                insert.Parameters.Add(new NpgsqlParameter { Value = gc });
                insert.Parameters.Add(new NpgsqlParameter { Value = Guid.CreateVersion7() });
                insert.Parameters.Add(new NpgsqlParameter { Value = seq });
                insert.Parameters.Add(new NpgsqlParameter { Value = owner });
                await insert.ExecuteNonQueryAsync(_ct);
            }
        }

        var messages = new List<Guid>();
        await using (var connection = await server.DataSource.OpenConnectionAsync(_ct))
        {
            await using var read = new NpgsqlCommand("SELECT message_id FROM gc_message WHERE first_seq IN (9001, 9002) ORDER BY first_seq", connection);
            await using var reader = await read.ExecuteReaderAsync(_ct);
            while (await reader.ReadAsync(_ct))
            {
                messages.Add(reader.GetGuid(0));
            }
        }

        var client = new WireKanbanBoardCommandClient(wire);
        var project = Assert.IsType<CreateBoardResult.Applied>(await client.CreateBoardAsync("Phone board", null, _ct)).ProjectId;
        var a = Assert.IsType<PinCardResult.Created>(await client.PinCardAsync(project, gc, messages[0], "Write the design doc", _ct)).TaskId;
        var b = Assert.IsType<PinCardResult.Created>(await client.PinCardAsync(project, gc, messages[1], "Ship the design doc", _ct)).TaskId;
        Assert.IsType<EdgeResult.Added>(await client.AddEdgeAsync(project, a, b, _ct));
        return project;
    }

    private static IEnumerable<string> Texts(Control root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).Where(t => t.Length > 0);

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
