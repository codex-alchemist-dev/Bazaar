using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.CompanyGrowth;
using Bazaar.Client.Linux;
using Bazaar.Client.Linux.Updates;
using Bazaar.Client.MemoryInbox;
using Bazaar.Client.MemoryInbox.Avalonia;
using Bazaar.Contracts.Panes;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Constellation.Memory;
using Bazaar.Server.Constellation.Memory.Notes;
using Bazaar.Server.Constellation.Memory.Trust;
using Bazaar.Server.Constellation.MemoryInbox;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Taint;
using Npgsql;

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>A fresh company whose host maps the optional memory inbox routes over a throwaway git Vault for the agents' notes.</summary>
public sealed class MemoryInboxCompanyFixture : FreshCompanyFixture
{
    private static readonly Guid _vaultId = Guid.Parse("00000000-0000-0000-0000-0000000000f4");

    /// <summary>The Vault working tree the memory tools read and write (<c>agents/&lt;agent&gt;/memory/</c>).</summary>
    public string VaultRoot { get; } = Path.Combine(Path.GetTempPath(), "bazaar-meminbox-e2e-vault-" + Guid.NewGuid().ToString("N"));

    protected override IReadOnlyDictionary<string, string> ExtraEnvironment => new Dictionary<string, string>
    {
        ["Cdax__Modules__memory-inbox__Enabled"] = "true",
        ["Memory__Vault__RepoPath"] = VaultRoot,
        ["Memory__Vault__WriterName"] = "Writer",
        ["Memory__Vault__WriterEmail"] = "writer@example.invalid",
        ["Memory__Vault__AuthorEmailFormat"] = "{agent}@agents.example.invalid",
        ["Memory__Vault__VaultId"] = _vaultId.ToString(),
        ["Constellation__VaultId"] = _vaultId.ToString(),
    };

    protected override void PrepareDataRoot(string dataRoot)
    {
        Directory.CreateDirectory(VaultRoot);
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Writer");
        Git("config", "user.email", "writer@example.invalid");
        Git("config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(VaultRoot, "Index.md"), "# Vault\n");
        File.WriteAllText(Path.Combine(VaultRoot, ".gitattributes"), "* text=auto eol=lf\n");
        Git("add", "-A");
        Git("commit", "-q", "-m", "initial");
    }

    /// <summary>Writes a note file and commits it, the way an earlier agent turn would have.</summary>
    public void CommitNote(string path, string text)
    {
        var full = Path.Combine(VaultRoot, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        Git("add", "-A");
        Git("commit", "-q", "-m", "seed " + path);
    }

    private void Git(params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = VaultRoot, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args)
        {
            start.ArgumentList.Add(a);
        }

        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, "git " + string.Join(' ', args) + ": " + process.StandardError.ReadToEnd());
    }
}

/// <summary>
/// Doc 08 section 7.7 (PROPOSED), driven against a real host with a real passkey sign-in: the owner opens the Memory inbox pane in the Linux head, sees
/// the candidates held for an agent, reads one beside the note on disk, promotes it (a commit in the real git Vault), rejects another, sees a stale one,
/// and erases the agent's memory after typing the agent's name (tombstones in the Vault, the held rows gone). Each decision and the erase leave a message in
/// the agent's own chat, counted in the database. The windows are saved as PNGs.
/// </summary>
public sealed class MemoryInboxAgainstRealServerTests(MemoryInboxCompanyFixture server) : IClassFixture<MemoryInboxCompanyFixture>
{
    private const string _model = "freellmapi:fake/e2e-model";
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private static string NoteText(string id, string title, string body)
    {
        var note = new MemoryNote(id, MemoryNoteTypes.TypeFor(MemoryKind.Semantic), title, null, MemoryKind.Semantic, MemoryNoteStatus.Active, 1,
            MemoryTier.AgentVerified, ContentTrust.Agent, false, null, [], [], null, []);
        return NoteDocument.Create(note, body).Serialize();
    }

    [AvaloniaFact]
    public async Task The_owner_reads_promotes_rejects_and_erases_held_memory_from_the_pane()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        var (http, _, token) = await server.CreateCompanyAndSignInAsync("Memory Co", "Memory Owner", _ct);
        using var _ = http;
        var endpoint = new ServerEndpoint(new Uri(server.Origin + "/"), token);
        var hire = await HttpCompanyGrowthClient.Create(endpoint).AddAgentAsync(new AddAgentInput("Ada", "You review code carefully and answer briefly.", "Reviewer", [], [_model]), _ct);
        Assert.Equal(AddAgentStatus.Hired, hire.Status);
        var agentId = Guid.Parse(hire.AgentId!);
        var agent = agentId.ToString("D");

        // The agent's notes on disk, and what a dreaming pass left in the inbox (seeded through the sealed store the host reads).
        var habitPath = $"agents/{agent}/memory/semantic/standup-habit.md";
        var retryPath = $"agents/{agent}/memory/semantic/retry-policy.md";
        server.CommitNote(habitPath, NoteText("01JAAAAAAAAAAAAAAAAAAAAAA1", "Standup habit", "Post the standup note before 9."));
        server.CommitNote(retryPath, NoteText("01JAAAAAAAAAAAAAAAAAAAAAA2", "Retry policy", "Retry three times."));
        var store = OpenStore();
        var promote = Item(agent, InboxOp.Rewrite, InboxKind.Patch, habitPath, 1, "Standup habit", NoteText("01JAAAAAAAAAAAAAAAAAAAAAA1", "Standup habit", "Post the standup note in the project GC before 9."), "say where");
        var reject = Item(agent, InboxOp.Create, InboxKind.FailureLesson, $"agents/{agent}/memory/failures/missed-standup.md", null, "Missed the standup",
            NoteText("01JAAAAAAAAAAAAAAAAAAAAAA3", "Missed the standup", "Set a reminder before rest."), "from an episode");
        var stale = Item(agent, InboxOp.Rewrite, InboxKind.Patch, retryPath, 7, "Retry policy", NoteText("01JAAAAAAAAAAAAAAAAAAAAAA2", "Retry policy", "Retry five times."), "contradicts a newer note");
        await store.AddAsync([promote, reject, stale], _ct);

        var state = Path.Combine(Path.GetTempPath(), "bazaar-meminbox-e2e-" + Guid.NewGuid().ToString("N"));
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
            head = LinuxHead.Create(new LinuxHeadOptions(null, new LinuxPaths(state), [], updates, state, "e2e", log.Add));
            head.Window.Width = 1200;
            head.Window.Height = 900;
            head.Window.Show();

            Assert.Contains(head.Loaded.Commands, c => c.Id == MemoryInboxPaneModule.OpenCommandId);
            await head.ShowAsync(PaneKinds.MemoryInbox, _ct);
            var w = head.Window;
            await WaitForAsync(() => Find<Button>(w, "InboxRow-" + promote.Id.ToString("N")) is not null, () => Failure("The held candidates never listed.", w, log));
            Assert.NotNull(Find<Button>(w, "InboxRow-" + reject.Id.ToString("N")));
            Assert.NotNull(Find<Button>(w, "InboxRow-" + stale.Id.ToString("N")));
            Screenshots.Save(w, "40-memory-inbox-list");

            // Read the correction beside the note on disk: read-only text under the untrusted label, and a diff.
            // Keyboard only (doc 100 section 3): Enter opens the newest row, j walks down the list to the correction.
            var layout = Find<Border>(w, "InboxLayout")!;
            Press(layout, global::Avalonia.Input.Key.Enter);
            await WaitForAsync(() => TextOf(w, "SelectedTitle") == "Retry policy", () => Failure("Enter never opened the first row.", w, log));
            Press(layout, global::Avalonia.Input.Key.J);
            await WaitForAsync(() => TextOf(w, "SelectedTitle") == "Missed the standup", () => Failure("j never moved to the second row.", w, log));
            Press(layout, global::Avalonia.Input.Key.J);
            await WaitForAsync(() => Find<TextBox>(w, "ProposedText") is not null && TextOf(w, "SelectedTitle") == "Standup habit", () => Failure("The proposed text never showed.", w, log));
            Assert.True(Find<TextBox>(w, "ProposedText")!.IsReadOnly);
            Assert.Contains("Post the standup note in the project GC before 9.", Find<TextBox>(w, "ProposedText")!.Text, StringComparison.Ordinal);
            Assert.Contains("Post the standup note before 9.", Find<TextBox>(w, "CurrentText")!.Text, StringComparison.Ordinal);
            Assert.Contains("untrusted", Find<TextBlock>(w, "UntrustedLabel")!.Text, StringComparison.Ordinal);
            Screenshots.Save(w, "41-memory-inbox-diff");

            var messages = await MessagesInHomeGcAsync();
            Click(w, "PromoteT2Button");
            await WaitForAsync(() => TextOf(w, "SelectedStatus") == "Promoted", () => Failure("Promote never finished.", w, log));
            Assert.Equal("promoted", (string?)await ScalarAsync("SELECT status FROM constellation_memory_inbox_item WHERE id = $1", promote.Id));
            Assert.Contains("Post the standup note in the project GC before 9.", File.ReadAllText(Path.Combine(server.VaultRoot, habitPath)), StringComparison.Ordinal);
            await WaitForMessagesAsync(messages + 1, w, log);
            Screenshots.Save(w, "42-memory-inbox-promoted");

            // Reject the lesson with a reason: nothing is written.
            Click(w, "InboxRow-" + reject.Id.ToString("N"));
            await WaitForAsync(() => Find<Button>(w, "RejectButton") is { IsEnabled: true }, () => Failure("Reject never turned on.", w, log));
            Find<TextBox>(w, "RejectReason")!.Text = "Already covered by the standup note.";
            Click(w, "RejectButton");
            await WaitForAsync(() => TextOf(w, "SelectedStatus") == "Rejected", () => Failure("Reject never finished.", w, log));
            Assert.Equal("rejected", (string?)await ScalarAsync("SELECT status FROM constellation_memory_inbox_item WHERE id = $1", reject.Id));
            Assert.False(File.Exists(Path.Combine(server.VaultRoot, $"agents/{agent}/memory/failures/missed-standup.md")));
            await WaitForMessagesAsync(messages + 2, w, log);

            // The third was proposed against a version the note has moved past: promoting it writes nothing and it lists as stale.
            Click(w, "InboxRow-" + stale.Id.ToString("N"));
            await WaitForAsync(() => Find<Button>(w, "PromoteT3Button") is { IsEnabled: true }, () => Failure("Promote T3 never turned on.", w, log));
            Click(w, "PromoteT3Button");
            await WaitForAsync(() => TextOf(w, "ActionNotice").Contains("nothing was written", StringComparison.Ordinal), () => Failure("The stale notice never showed.", w, log));
            Assert.Equal("Stale", TextOf(w, "SelectedStatus"));
            Assert.Equal("stale", (string?)await ScalarAsync("SELECT status FROM constellation_memory_inbox_item WHERE id = $1", stale.Id));
            Assert.Contains("Retry three times.", File.ReadAllText(Path.Combine(server.VaultRoot, retryPath)), StringComparison.Ordinal);
            await WaitForMessagesAsync(messages + 3, w, log);
            Screenshots.Save(w, "43-memory-inbox-stale");

            // Erase the agent's memory: nothing is sent until the name is typed.
            Click(w, "EraseOpenButton");
            await WaitForAsync(() => Find<ComboBox>(w, "EraseAgent") is not null, () => Failure("The erase form never opened.", w, log));
            await WaitForAsync(() => Find<ComboBox>(w, "EraseAgent")!.ItemCount > 0, () => Failure("The erase form listed no agent.", w, log));
            Find<ComboBox>(w, "EraseAgent")!.SelectedIndex = Find<ComboBox>(w, "EraseAgent")!.Items.Cast<string>().ToList().IndexOf("Ada");
            await WaitForAsync(() => Find<ComboBox>(w, "EraseMode") is not null, () => Failure("The selector never showed.", w, log));
            Find<ComboBox>(w, "EraseMode")!.SelectedIndex = (int)EraseMode.All;
            await WaitForAsync(() => Find<Button>(w, "ErasePreviewButton") is not null, () => Failure("The erase preview button never showed.", w, log));
            Click(w, "ErasePreviewButton");
            await WaitForAsync(() => Find<Button>(w, "EraseConfirmButton") is not null, () => Failure("The erase preview never showed.", w, log));
            Assert.False(Find<Button>(w, "EraseConfirmButton")!.IsEnabled);
            Assert.Contains("git history", TextOf(w, "ErasePreviewText"), StringComparison.Ordinal);
            Assert.Contains("Retry three times.", File.ReadAllText(Path.Combine(server.VaultRoot, retryPath)), StringComparison.Ordinal);
            Screenshots.Save(w, "44-memory-inbox-erase-preview");

            Find<TextBox>(w, "EraseConfirmBox")!.Text = "Ada";
            await WaitForAsync(() => Find<Button>(w, "EraseConfirmButton")!.IsEnabled, () => Failure("Confirm never turned on.", w, log));
            Click(w, "EraseConfirmButton");
            await WaitForAsync(() => TextOf(w, "EraseNotice").StartsWith("Erased", StringComparison.Ordinal), () => Failure("The erase never finished.", w, log));
            Assert.Contains("[erased]", File.ReadAllText(Path.Combine(server.VaultRoot, habitPath)), StringComparison.Ordinal);
            Assert.Contains("[erased]", File.ReadAllText(Path.Combine(server.VaultRoot, retryPath)), StringComparison.Ordinal);
            Assert.DoesNotContain("project GC", File.ReadAllText(Path.Combine(server.VaultRoot, habitPath)), StringComparison.Ordinal);
            Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM constellation_memory_inbox_item WHERE agent_id = $1", agent));
            await WaitForMessagesAsync(messages + 4, w, log);
            Screenshots.Save(w, "45-memory-inbox-erased");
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
            foreach (var dir in new[] { state, server.VaultRoot })
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private static InboxItem Item(string agent, InboxOp op, InboxKind kind, string path, long? baseVersion, string title, string text, string reason) =>
        new(Guid.CreateVersion7(), agent, op, kind, path, baseVersion, text, title, [], false, reason, "e2e-run", InboxStatus.Pending, null, null, null, DateTimeOffset.UtcNow);

    /// <summary>The store the host reads: the same table, sealed under the host's own key file.</summary>
    private PgMemoryInboxStore OpenStore()
    {
        var kek = FileKekProvider.Open(Path.Combine(server.DataRoot, "keys", "kek.bin"), KekOpenMode.OpenExisting);
        return new PgMemoryInboxStore(server.DataSource, new ColumnSealer(new PostgresColumnDekStore(server.DataSource, kek)));
    }

    /// <summary>How many messages the agent's home chat holds ("Ada: handover", doc 08 section 7.4 item 4). Every decision and the erase say what they did there.</summary>
    private async Task<long> MessagesInHomeGcAsync() => (long)(await ScalarAsync("SELECT count(*) FROM gc_message m JOIN gc g ON g.gc_id = m.gc_id WHERE g.title = 'Ada: handover'"))!;

    private async Task WaitForMessagesAsync(long atLeast, Control root, List<string> log)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (await MessagesInHomeGcAsync() >= atLeast)
            {
                return;
            }

            Dispatcher.UIThread.RunJobs();
            await Task.Delay(100);
        }

        Assert.Fail(Failure($"The agent's home chat never reached {atLeast} message(s).", root, log));
    }

    private async Task<object?> ScalarAsync(string sql, params object[] args)
    {
        await using var command = new NpgsqlCommand(sql, await server.DataSource.OpenConnectionAsync(_ct));
        foreach (var arg in args)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = arg });
        }

        try
        {
            return await command.ExecuteScalarAsync(_ct);
        }
        finally
        {
            await command.Connection!.DisposeAsync();
        }
    }

    private static T? Find<T>(Control root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    private static string TextOf(Control root, string name) => Find<TextBlock>(root, name)?.Text ?? "";

    private static void Press(Control target, global::Avalonia.Input.Key key)
    {
        Dispatcher.UIThread.RunJobs();
        target.RaiseEvent(new global::Avalonia.Input.KeyEventArgs { RoutedEvent = global::Avalonia.Input.InputElement.KeyDownEvent, Key = key });
    }

    private static void Click(Control root, string name)
    {
        Dispatcher.UIThread.RunJobs();
        Find<Button>(root, name)!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }

    private string Failure(string what, Control root, List<string> log) =>
        what + "\nTexts: " + string.Join(" | ", root.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").Where(t => t.Length > 0)) + "\nLog: " + string.Join("\n", log) + "\nHost:\n" + server.HostOutput;

    private static async Task WaitForAsync(Func<bool> condition, Func<string> failure, TimeSpan? patience = null)
    {
        var deadline = DateTime.UtcNow + (patience ?? TimeSpan.FromSeconds(60));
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
