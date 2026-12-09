using System.Text;
using System.Text.Json;
using Bazaar.Server.CodingEdit;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.CodingRunner.Tests;

/// <summary>The edit path writes through the guest wire (doc 17: edits go through the guest channel, doc 16).</summary>
public sealed class GuestEditTests
{
    private const string _root = "/work/wt";

    internal sealed class FakeWire : Bazaar.Server.VmTransport.IGuestChannel
    {
        // Get and put take absolute guest paths; delete, list and resolve take paths relative to the worktree root.
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

        public List<string> Puts { get; } = [];

        public Task<ExecResult> ExecAsync(ExecRequest req, Func<OutputChunk, Task> onOutput, CancellationToken ct) =>
            throw new NotSupportedException();

        public async Task PutFileAsync(string guestPath, Stream content, string sha256, CancellationToken ct)
        {
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, ct);
            Files[guestPath] = copy.ToArray();
            Puts.Add(guestPath);
        }

        public async Task GetFileAsync(string guestPath, Stream sink, CancellationToken ct)
        {
            if (!Files.TryGetValue(guestPath, out var bytes))
            {
                throw new GuestFileException("file not found");
            }

            await sink.WriteAsync(bytes, ct);
        }

        public Task DeleteFileAsync(string relativePath, CancellationToken ct)
        {
            Files.Remove(_root + "/" + relativePath);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<GuestDirectoryEntry>> ListFilesAsync(string relativeDir, CancellationToken ct) =>
            throw new NotSupportedException();

        // Every path resolves to itself, so no symlink is involved.
        public Task<string?> ResolveRealPathAsync(string relativePath, CancellationToken ct) => Task.FromResult<string?>(relativePath);

        public Task<IGuestPty> OpenPtyAsync(int cols, int rows, CancellationToken ct) => throw new NotSupportedException();
    }

    internal sealed class Guests(GuestWorktreeTarget? target) : IGuestWorktreeSource
    {
        public ValueTask<GuestWorktreeTarget?> ResolveAsync(string agentId, string worktreeKey, CancellationToken cancellationToken) =>
            ValueTask.FromResult(target);
    }

    private static CodingToolCall Edit(string path, string content)
    {
        var args = JsonElement.Parse($"{{\"path\":\"{path}\",\"content\":\"{content}\"}}");
        return new CodingToolCall("agent-ana", "session-1", "edit", args, WorktreeKey: "wt");
    }

    internal static EditToolHandler Handler(IGuestWorktreeSource guests) => new(
        new EditToolRouter([new WholeFileEditTool(), new LineAnchoredEditTool(), new SearchReplaceEditTool()], new EditMetrics()),
        _ => EditFormat.WholeFile,
        guests);

    [Fact]
    public async Task An_edit_is_written_through_the_guest_wire_at_the_worktree_path()
    {
        var wire = new FakeWire();
        var target = new GuestWorktreeTarget(new Bazaar.Server.Coding.Workspace.InMemoryGuestChannel(), _root, wire);

        var output = await Handler(new Guests(target)).ExecuteAsync(Edit("docs/new.md", "one\\n"), CancellationToken.None);

        Assert.Equal(0, output.Outcome.ExitCode);
        Assert.Equal(["/work/wt/docs/new.md"], wire.Puts);
        Assert.Equal("one\n"u8.ToArray(), wire.Files["/work/wt/docs/new.md"]);
    }

    [Fact]
    public async Task An_edit_with_no_guest_file_wire_is_refused_and_writes_nothing()
    {
        var wire = new FakeWire();
        var target = new GuestWorktreeTarget(new Bazaar.Server.Coding.Workspace.InMemoryGuestChannel(), _root, Files: null);

        var output = await Handler(new Guests(target)).ExecuteAsync(Edit("docs/new.md", "one\\n"), CancellationToken.None);

        Assert.Equal(1, output.Outcome.ExitCode);
        Assert.Empty(wire.Puts);
    }

    [Fact]
    public async Task An_edit_for_an_unknown_worktree_is_refused()
    {
        var output = await Handler(new Guests(null)).ExecuteAsync(Edit("docs/new.md", "one\\n"), CancellationToken.None);

        Assert.Equal(1, output.Outcome.ExitCode);
    }

    private static (EditToolHandler Handler, FakeWire Wire, ReadLedger Ledger) WithExistingFile(bool requireRead = true)
    {
        var wire = new FakeWire();
        wire.Files["/work/wt/a.txt"] = "old\n"u8.ToArray();
        var target = new GuestWorktreeTarget(new Bazaar.Server.Coding.Workspace.InMemoryGuestChannel(), _root, wire);
        var ledger = new ReadLedger();
        var handler = new EditToolHandler(
            new EditToolRouter([new WholeFileEditTool(), new LineAnchoredEditTool(), new SearchReplaceEditTool()], new EditMetrics()),
            _ => EditFormat.WholeFile,
            new Guests(target),
            ledger,
            requireRead);
        return (handler, wire, ledger);
    }

    [Fact]
    public async Task Overwriting_an_existing_file_that_was_never_read_is_refused_and_writes_nothing()
    {
        var (handler, wire, _) = WithExistingFile();

        var output = await handler.ExecuteAsync(Edit("a.txt", "new\\n"), CancellationToken.None);

        Assert.Equal(1, output.Outcome.ExitCode);
        Assert.Contains("NotRead", output.Output, StringComparison.Ordinal);
        Assert.Empty(wire.Puts);
    }

    [Fact]
    public async Task Overwriting_a_file_after_reading_its_current_bytes_is_allowed_and_a_second_overwrite_needs_no_read()
    {
        var (handler, wire, ledger) = WithExistingFile();
        ledger.Record("agent-ana", "wt", "a.txt", ContentHash.Sha256Hex("old\n"u8.ToArray()));

        var first = await handler.ExecuteAsync(Edit("a.txt", "new\\n"), CancellationToken.None);
        var second = await handler.ExecuteAsync(Edit("a.txt", "newer\\n"), CancellationToken.None);

        Assert.Equal(0, first.Outcome.ExitCode);
        Assert.Equal(0, second.Outcome.ExitCode);
        Assert.Equal("newer\n"u8.ToArray(), wire.Files["/work/wt/a.txt"]);
    }

    [Fact]
    public async Task Overwriting_a_file_that_changed_since_it_was_read_is_refused()
    {
        var (handler, wire, ledger) = WithExistingFile();
        ledger.Record("agent-ana", "wt", "a.txt", ContentHash.Sha256Hex("older\n"u8.ToArray()));

        var output = await handler.ExecuteAsync(Edit("a.txt", "new\\n"), CancellationToken.None);

        Assert.Equal(1, output.Outcome.ExitCode);
        Assert.Empty(wire.Puts);
    }

    [Fact]
    public async Task The_prior_read_rule_can_be_turned_off_by_the_setting()
    {
        var (handler, wire, _) = WithExistingFile(requireRead: false);

        var output = await handler.ExecuteAsync(Edit("a.txt", "new\\n"), CancellationToken.None);

        Assert.Equal(0, output.Outcome.ExitCode);
        Assert.Equal("new\n"u8.ToArray(), wire.Files["/work/wt/a.txt"]);
    }

    [Fact]
    public async Task An_edit_by_another_agent_does_not_borrow_this_agents_read()
    {
        var (handler, wire, ledger) = WithExistingFile();
        ledger.Record("agent-bob", "wt", "a.txt", ContentHash.Sha256Hex("old\n"u8.ToArray()));

        var output = await handler.ExecuteAsync(Edit("a.txt", "new\\n"), CancellationToken.None);

        Assert.Equal(1, output.Outcome.ExitCode);
        Assert.Empty(wire.Puts);
    }

    [Fact]
    public async Task The_adapter_maps_absolute_guest_paths_to_worktree_relative_wire_paths()
    {
        var wire = new FakeWire();
        wire.Files["/work/wt/a.txt"] = "hi"u8.ToArray();
        var adapter = new GuestChannelFileAdapter(wire, _root);

        Assert.Equal("hi"u8.ToArray(), await adapter.GetFileAsync("/work/wt/a.txt", CancellationToken.None));
        Assert.Null(await adapter.GetFileAsync("/work/wt/none.txt", CancellationToken.None));
        Assert.Equal("/work/wt/a.txt", await adapter.ResolveRealPathAsync("/work/wt/a.txt", CancellationToken.None));
        Assert.Equal("/work/wt", await adapter.ResolveRealPathAsync("/work/wt", CancellationToken.None));

        await adapter.DeleteFileAsync("/work/wt/a.txt", CancellationToken.None);
        Assert.False(wire.Files.ContainsKey("/work/wt/a.txt"));
    }

    [Fact]
    public async Task The_adapter_refuses_a_path_outside_the_worktree_root()
    {
        var adapter = new GuestChannelFileAdapter(new FakeWire(), _root);

        await Assert.ThrowsAsync<ArgumentException>(() => adapter.DeleteFileAsync("/etc/passwd", CancellationToken.None));
    }
}
