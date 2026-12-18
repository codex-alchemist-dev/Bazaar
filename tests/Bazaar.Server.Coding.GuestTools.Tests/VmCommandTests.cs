using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Vms;
using Bazaar.Server.Agents;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.Coding.GuestTools.Tests;

/// <summary>
/// The in-VM <c>bazaar</c> command end to end (doc 17 "In-VM bazaar command"): command, guest socket or named pipe, guest channel, handler,
/// dispatcher. Each transport-facing test runs over the Linux socket and over the named pipe a Windows guest uses.
/// </summary>
public sealed class VmCommandTests
{
    private static readonly string[] _allowlist = ["shell", "gc.ping", "run_checks", "memory_store"];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_ping_from_the_vm_is_a_normal_gc_message_by_the_agent_and_a_step_of_its_turn(bool pipe)
    {
        await using var rig = await VmCommandRig.StartAsync(pipe);
        var turnId = await rig.StartTurnAsync(_allowlist);

        var (exit, stdout, stderr) = await rig.RunCommandAsync(
            "gc.ping", "--json", $$"""{"message":"please review the parser","toAgentIds":["{{VmCommandRig.TeammateId:D}}"]}""");

        Assert.True(exit == 0, $"exit {exit}: {stdout} {stderr}");
        var message = Assert.Single(rig.Log.Requests);
        Assert.Equal((VmCommandRig.GcId, VmCommandRig.AgentId), (message.GcId, message.AuthorId));
        var text = Encoding.UTF8.GetString(message.Message!.BodyCiphertext.Span);
        Assert.Contains("@lee", text, StringComparison.Ordinal);
        Assert.Contains("please review the parser", text, StringComparison.Ordinal);

        var step = Assert.Single(await rig.Stores.ListAsync(turnId));
        Assert.Equal((TurnStepKind.Tool, TurnStepStatus.Completed), (step.Kind, step.Status));
        Assert.Contains(rig.Audit.Entries, e => e.Kind == GuestToolScope.AuditKind && e.Payload.Contains("gc.ping", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tools_lists_only_the_allowed_tools_the_vm_may_reach(bool pipe)
    {
        await using var rig = await VmCommandRig.StartAsync(pipe);
        await rig.StartTurnAsync(_allowlist);

        var (exit, stdout, _) = await rig.RunCommandAsync("tools");

        Assert.Equal(0, exit);
        var tools = JsonElement.Parse(stdout).GetProperty("tools").EnumerateArray().Select(t => t.GetString()).ToArray();
        Assert.Equal(["gc.ping", "memory_store"], tools);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shell_is_not_reachable_from_the_vm_and_nothing_runs(bool pipe)
    {
        await using var rig = await VmCommandRig.StartAsync(pipe);
        var turnId = await rig.StartTurnAsync(_allowlist);

        var (exit, stdout, _) = await rig.RunCommandAsync("shell", "--json", """{"argv":["id"]}""");

        Assert.Equal(2, exit);
        Assert.Contains("not_reachable_from_vm", stdout, StringComparison.Ordinal);
        Assert.Equal(0, rig.Shell.Runs);
        Assert.Empty(await rig.Stores.ListAsync(turnId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task With_no_running_turn_the_call_is_refused_and_nothing_is_posted(bool pipe)
    {
        await using var rig = await VmCommandRig.StartAsync(pipe);

        var (exit, stdout, _) = await rig.RunCommandAsync("gc.ping", "--json", """{"message":"hi"}""");

        Assert.Equal(2, exit);
        Assert.Contains("no_running_turn", stdout, StringComparison.Ordinal);
        Assert.Empty(rig.Log.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_tool_outside_the_turn_allowlist_is_refused(bool pipe)
    {
        await using var rig = await VmCommandRig.StartAsync(pipe);
        await rig.StartTurnAsync(["shell"]);

        var (exit, stdout, _) = await rig.RunCommandAsync("gc.ping", "--json", """{"message":"hi"}""");

        Assert.Equal(2, exit);
        Assert.Contains("not_allowed", stdout, StringComparison.Ordinal);
        Assert.Empty(rig.Log.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_turn_at_its_step_cap_takes_no_more_calls(bool pipe)
    {
        await using var rig = await VmCommandRig.StartAsync(pipe);
        await rig.StartTurnAsync(_allowlist, stepCap: 1);

        Assert.Equal(0, (await rig.RunCommandAsync("memory_store")).Exit);
        var (exit, stdout, _) = await rig.RunCommandAsync("memory_store");

        Assert.Equal(2, exit);
        Assert.Contains("step_cap", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_caller_comes_from_the_channel_so_another_channel_naming_the_same_vm_is_refused()
    {
        await using var rig = await VmCommandRig.StartAsync();
        await rig.StartTurnAsync(_allowlist);

        var reply = await rig.Handler.HandleAsync(VmCommandRig.VmId, new StrayChannel(), "gc.ping", """{"message":"hi"}""", CancellationToken.None);

        Assert.Equal(ToolCallStatus.Refused, reply.Status);
        Assert.Contains("unknown_guest", reply.ResultJson, StringComparison.Ordinal);
        Assert.Empty(rig.Log.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_secret_reaches_the_guest_and_its_socket_is_private(bool pipe)
    {
        await using var rig = await VmCommandRig.StartAsync(pipe);
        var turnId = await rig.StartTurnAsync(_allowlist);

        Assert.Equal(0, (await rig.RunCommandAsync("gc.ping", "--json", """{"message":"status update"}""")).Exit);

        // The guest stores nothing for the command: only its socket, private to the agent's user (a pipe leaves no file in the guest's roots).
        if (pipe)
        {
            Assert.Empty(Directory.GetFiles(rig.Root, "*", SearchOption.AllDirectories));
        }
        else if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(rig.SocketPath)!));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(rig.SocketPath));
            Assert.Equal([rig.SocketPath], Directory.GetFiles(rig.Root, "*", SearchOption.AllDirectories));
        }

        await rig.Channel.DisposeAsync();

        // The host sent the guest only the tool result: no identity, turn, session or credential travels back into the VM.
        byte[] sent;
        lock (rig.ToGuest)
            sent = rig.ToGuest.ToArray();
        var frames = new List<GuestMessage>();
        using (var read = new MemoryStream(sent))
        {
            while (await GuestFrameCodec.ReadAsync(read, CancellationToken.None) is { } frame)
                frames.Add(frame);
        }

        var result = Assert.IsType<ToolResult>(Assert.Single(frames, f => f is not Heartbeat));
        Assert.Equal(ToolCallStatus.Ran, result.Status);
        var wire = Encoding.UTF8.GetString(sent);
        foreach (var secret in new[] { turnId.ToString("D"), VmCommandRig.SessionId.ToString("D"), VmCommandRig.AgentId.ToString("D"), VmCommandRig.Nonce })
            Assert.DoesNotContain(secret, wire, StringComparison.OrdinalIgnoreCase);

    }

    [Fact]
    public async Task A_bad_json_argument_is_refused_by_the_command_before_it_connects()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = await Bazaar.Guest.Agent.BazaarCommand.RunAsync(["--socket", "/nonexistent/tools.sock", "gc.ping", "--json", "[1]"], stdout, stderr);

        Assert.Equal(2, exit);
        Assert.Contains("JSON object", stderr.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("gc.ping", true)]
    [InlineData("memory_store", true)]
    [InlineData("context.replace", true)]
    [InlineData("shell", false)]
    [InlineData("run_checks", false)]
    [InlineData("git_push_draft_pr", false)]
    [InlineData("gc.", false)]
    [InlineData("", false)]
    public void Scope_holds_coordination_and_context_tools_only(string tool, bool reachable) =>
        Assert.Equal(reachable, GuestToolScope.IsReachable(tool));

    private sealed class StrayChannel : IGuestChannel
    {
        public Task<ExecResult> ExecAsync(ExecRequest req, Func<OutputChunk, Task> onOutput, CancellationToken ct) => throw new NotSupportedException();

        public Task PutFileAsync(string guestPath, Stream content, string sha256, CancellationToken ct) => throw new NotSupportedException();

        public Task GetFileAsync(string guestPath, Stream sink, CancellationToken ct) => throw new NotSupportedException();

        public Task DeleteFileAsync(string relativePath, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<GuestDirectoryEntry>> ListFilesAsync(string relativeDir, CancellationToken ct) => throw new NotSupportedException();

        public Task<string?> ResolveRealPathAsync(string relativePath, CancellationToken ct) => throw new NotSupportedException();

        public Task<IGuestPty> OpenPtyAsync(int cols, int rows, CancellationToken ct) => throw new NotSupportedException();
    }
}
