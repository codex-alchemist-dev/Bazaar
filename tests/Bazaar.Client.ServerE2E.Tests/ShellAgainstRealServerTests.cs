using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Linux;
using Bazaar.Client.Linux.Updates;
using Bazaar.Client.RyuseiFuda.Board;
using Bazaar.Contracts.Panes;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Npgsql;

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>
/// GAPS.md row 4: the shell the Linux head composes (<see cref="LinuxHead"/>: GC rail and chat, pane tabs, the start dashboard, the board)
/// signed in to a real host that was made by the create-company flow and has no development token. The head starts the way a real
/// start does: the server address comes from <c>BAZAAR_SERVER_URL</c>, the credential is the signed-in session's token, and every
/// pane reads from the host. The windows are saved as PNGs and a pane that renders blank fails the test.
/// </summary>
public sealed class ShellAgainstRealServerTests(FreshCompanyFixture server) : IClassFixture<FreshCompanyFixture>
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task The_shell_shows_the_company_chat_dashboard_and_board_from_the_real_host()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        // Before the company exists: the first agent's schedule is copied from the default shift when it is provisioned.
        await server.PutAgentsOnShiftAsync(_ct);
        var (http, _, token) = await server.CreateCompanyAndSignInAsync("Shell Co", "Shell Owner", _ct);
        using var _ = http;

        // A board with two cards and a blocker, made over the wire by the owner's own client the way the board's commands make them (doc 12).
        var board = await SeedBoardAsync(server, token);

        var state = Path.Combine(Path.GetTempPath(), "bazaar-shell-e2e-" + Guid.NewGuid().ToString("N"));
        var previousUrl = Environment.GetEnvironmentVariable("BAZAAR_SERVER_URL");
        var previousEndpoint = ClientServer.Current;
        Environment.SetEnvironmentVariable("BAZAAR_SERVER_URL", server.Origin + "/");
        ClientServer.Use(new ServerEndpoint(new Uri(server.Origin + "/")));
        ClientCredential.Use(() => token);
        var log = new List<string>();
        LinuxHead? head = null;
        try
        {
            // The same first step the head's Main takes: the bundled theme (Void) and the Fluent variant that goes with it, so text contrasts with the surface.
            LinuxTheme.ApplyAtStart([], _ => null, log.Add);
            var updates = UpdateHost.Create(_ => null, state, _ => { }, TimeProvider.System, action => action());
            head = LinuxHead.Create(new LinuxHeadOptions(null, new LinuxPaths(state), [], updates, state, "e2e", log.Add, board));
            head.Window.Width = 1500;
            head.Window.Height = 950;
            head.Window.Show();

            // The group chat list loads from the host and the first chat opens.
            await WaitForAsync(() => Texts(head.Window).Any(t => t.Contains("General", StringComparison.OrdinalIgnoreCase)), () => "The group chat rail never listed the company's chat.\nTexts: " + string.Join(" | ", Texts(head.Window)) + "\nLog: " + string.Join("\n", log) + "\nHost:\n" + server.HostOutput);
            await Task.Delay(1500);
            Dispatcher.UIThread.RunJobs();
            Screenshots.Save(head.Window, "10-shell-default");

            // Chat over the real socket: the person types in the draft box and sends; the message comes back from the host into the timeline.
            var draft = head.Window.GetVisualDescendants().OfType<TextBox>().First(box => box.Name == "DraftBox");
            draft.Text = "Hello from the shell";
            Dispatcher.UIThread.RunJobs();
            var send = head.Window.GetVisualDescendants().OfType<Button>().First(button => button.Name == "SendButton");
            send.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitForAsync(() => Texts(head.Window).Any(t => t.Contains("Hello from the shell", StringComparison.Ordinal)), () => "The sent message never appeared in the timeline.\nTexts: " + string.Join(" | ", Texts(head.Window)) + "\nLog: " + string.Join("\n", log) + "\nHost:\n" + server.HostOutput);

            // Mentions from the draft box (doc 01 "Mentions"): the person types "@Cl", the shell offers the chat's members (the roster
            // comes from gc.members), Tab takes "Claude", and Send posts a structured mention span that wakes the agent.
            draft.Text = "@Cl";
            Dispatcher.UIThread.RunJobs();
            var popup = head.Window.GetVisualDescendants().OfType<Border>().First(border => border.Name == "MentionPopup");
            await WaitForAsync(() => popup.IsVisible, () => "No mention suggestions appeared for '@Cl'.\nTexts: " + string.Join(" | ", Texts(head.Window)) + "\nLog: " + string.Join("\n", log) + "\nHost:\n" + server.HostOutput);
            Assert.Contains(Texts(head.Window), t => t.StartsWith("Claude", StringComparison.Ordinal));
            Screenshots.Save(head.Window, "10a-shell-chat-mention-offer");
            draft.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Tab, Source = draft });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("@Claude ", draft.Text);
            Assert.False(popup.IsVisible);
            draft.Text += "please say hello";
            Dispatcher.UIThread.RunJobs();
            send.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitForAsync(() => Texts(head.Window).Any(t => t.Contains("please say hello", StringComparison.Ordinal)) || head.Window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Inlines is { Count: > 0 } && string.Concat(t.Inlines.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text)).Contains("please say hello", StringComparison.Ordinal)), () => "The mention message never appeared.\nTexts: " + string.Join(" | ", Texts(head.Window)) + "\nHost:\n" + server.HostOutput);
            Assert.Equal(1L, await MentionRowsAsync());

            // The first agent answers in the same chat, from the scripted OpenAI-compatible source.
            await WaitForAsync(() => Texts(head.Window).Any(t => t.Contains(FakeModelUpstream.Reply, StringComparison.Ordinal)), () => "The first agent never answered.\n" + Task.Run(AgentDiagnostics).GetAwaiter().GetResult() + "\nTexts: " + string.Join(" | ", Texts(head.Window)) + "\nHost:\n" + server.HostOutput);
            Screenshots.Save(head.Window, "10b-shell-chat-after-send");

            foreach (var (kind, name) in new[] { (PaneKinds.Dashboard, "11-shell-dashboard"), (PaneKinds.Kanban, "12-shell-board"), (PaneKinds.Constellation, "13-shell-constellation") })
            {
                await head.ShowAsync(kind, _ct);
                await Task.Delay(kind == PaneKinds.Constellation ? 4500 : 2500);
                Dispatcher.UIThread.RunJobs();
                Screenshots.Save(head.Window, name);
                if (kind == PaneKinds.Constellation)
                {
                    // Vulkan is the only drawing path (owner, 2026-12-06). With no display to draw into, the pane says so in words instead of staying black.
                    Assert.Contains(Texts(head.Window), t => t.Contains("Vulkan", StringComparison.Ordinal));
                }

                if (kind == PaneKinds.Kanban)
                {
                    Assert.Contains(Texts(head.Window), t => t.Contains("Write the design doc", StringComparison.Ordinal));
                }
            }

            // The pane opened from a command keeps the tab strip (doc 41 section 4.9): the person can still move between panes.
            Assert.Contains(head.Window.GetVisualDescendants().OfType<Button>(), b => b.Name == Bazaar.Client.LayoutHost.LayoutRenderer.TabName);

            // Every theme draws the same screens from its own tokens (doc 93): the light Paper theme, live, without rebuilding the panes.
            await head.ShowAsync(PaneKinds.Dashboard, _ct);
            Assert.Equal("paper", head.SwitchTheme("paper"));
            await Task.Delay(1000);
            Dispatcher.UIThread.RunJobs();
            Screenshots.Save(head.Window, "14-shell-paper-dashboard");
            await head.ShowAsync(PaneKinds.Kanban, _ct);
            await Task.Delay(1000);
            Dispatcher.UIThread.RunJobs();
            Screenshots.Save(head.Window, "15-shell-paper-board");
            head.SwitchTheme("void");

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
            }
        }
    }

    internal static async Task<Guid> SeedBoardAsync(FreshCompanyFixture server, string token)
    {
        Guid gc;
        Guid owner;
        await using (var connection = await server.DataSource.OpenConnectionAsync(_ct))
        {
            gc = (Guid)(await Scalar(connection, "SELECT gc_id FROM gc ORDER BY created_at LIMIT 1"))!;
            owner = (Guid)(await Scalar(connection, "SELECT id FROM human WHERE role = 'owner'"))!;
            foreach (var (message, seq) in new[] { (Guid.CreateVersion7(), 9001L), (Guid.CreateVersion7(), 9002L) })
            {
                await using var insert = new NpgsqlCommand("INSERT INTO gc_message (gc_id, message_id, first_seq, author_id) VALUES ($1, $2, $3, $4)", connection);
                insert.Parameters.Add(new NpgsqlParameter { Value = gc });
                insert.Parameters.Add(new NpgsqlParameter { Value = message });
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

        var wire = new WireClient(
            new WebSocketWireTransportFactory(server.SocketUri),
            new JsonWireCodec(),
            new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-shell-board", DeviceClass = "linux", ClientBuild = "e2e", Credential = token },
            TimeProvider.System);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        var run = wire.RunAsync(stop.Token);
        try
        {
            var client = new WireKanbanBoardCommandClient(wire);
            var project = Assert.IsType<CreateBoardResult.Applied>(await client.CreateBoardAsync("Shell board", null, _ct)).ProjectId;
            var a = Assert.IsType<PinCardResult.Created>(await client.PinCardAsync(project, gc, messages[0], "Write the design doc", _ct)).TaskId;
            var b = Assert.IsType<PinCardResult.Created>(await client.PinCardAsync(project, gc, messages[1], "Ship the design doc", _ct)).TaskId;
            Assert.IsType<EdgeResult.Added>(await client.AddEdgeAsync(project, a, b, _ct));
            return project;
        }
        finally
        {
            await stop.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
        }
    }

    internal static async Task<object?> Scalar(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(_ct);
    }

    // The mention the draft box composed is a recorded one: gc_mention holds exactly one row for the first agent.
    private async Task<long> MentionRowsAsync()
    {
        await using var connection = await server.DataSource.OpenConnectionAsync(_ct);
        return (long)(await Scalar(connection, "SELECT count(*) FROM gc_mention m JOIN agent a ON a.agent_id = m.target_principal_id"))!;
    }

    private async Task<string> AgentDiagnostics()
    {
        var text = new System.Text.StringBuilder();
        await using var connection = await server.DataSource.OpenConnectionAsync(_ct);
        foreach (var sql in new[] { "SELECT agent_id, name, state FROM agent", "SELECT * FROM agent_model_policy" })
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync(_ct);
            while (await reader.ReadAsync(_ct))
            {
                text.AppendLine(string.Join(" | ", Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetName(i) + "=" + reader.GetValue(i))));
            }
        }

        return text.ToString();
    }

    internal static IEnumerable<string> Texts(Control root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").Where(t => t.Length > 0);

    internal static async Task WaitForAsync(Func<bool> condition, Func<string> failure)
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
