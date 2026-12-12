using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmTransport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.WhatIf.Harness.Tests;

public sealed class HarnessTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private static readonly Guid _sandbox = Guid.Parse("33333333-3333-7333-8333-333333333333");
    private static readonly SandboxHarnessRequest _request = new(Guid.NewGuid(), "a", _sandbox, "make the thing");

    private sealed class ScriptedGateway(params Func<ModelRequest, IEnumerable<ModelEvent>>[] script) : IModelGateway
    {
        private int _next;

        public List<ModelRequest> Requests { get; } = [];

        public async IAsyncEnumerable<ModelEvent> CallAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var step = script[Math.Min(_next++, script.Length - 1)];
            foreach (var ev in step(request))
                yield return ev;
            await Task.CompletedTask;
        }

        public Task<EmbeddingResult> EmbedAsync(EmbeddingRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Guest : IGuestChannel
    {
        public List<(string Cwd, string[] Argv)> Execs { get; } = [];

        public Dictionary<string, byte[]> Files { get; } = [];

        public Func<string, (int Code, string Out)> OnExec { get; set; } = _ => (0, "");

        public Task<ExecResult> ExecAsync(ExecRequest req, Func<OutputChunk, Task> onOutput, CancellationToken ct)
        {
            Execs.Add((req.Cwd, [.. req.Argv]));
            var (code, text) = OnExec(string.Join(' ', req.Argv));
            if (text.Length > 0)
                onOutput(new OutputChunk(0, "stdout", text));
            return Task.FromResult(new ExecResult(code, false, false));
        }

        public Task PutFileAsync(string guestPath, Stream content, string sha256, CancellationToken ct)
        {
            using var copy = new MemoryStream();
            content.CopyTo(copy);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(copy.ToArray())), sha256);
            Files[guestPath] = copy.ToArray();
            return Task.CompletedTask;
        }

        public Task GetFileAsync(string guestPath, Stream sink, CancellationToken ct)
        {
            if (!Files.TryGetValue(guestPath, out var bytes))
                throw new GuestFileException("missing");
            sink.Write(bytes);
            return Task.CompletedTask;
        }

        public Task DeleteFileAsync(string relativePath, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<GuestDirectoryEntry>> ListFilesAsync(string relativeDir, CancellationToken ct) => throw new NotSupportedException();

        public Task<string?> ResolveRealPathAsync(string relativePath, CancellationToken ct) => throw new NotSupportedException();

        public Task<IGuestPty> OpenPtyAsync(int cols, int rows, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Directory(IGuestChannel? channel) : IGuestChannelDirectory
    {
        public List<string> Asked { get; } = [];

        public ValueTask<AgentGuest?> TryGetAsync(string agentId, GuestOs os, CancellationToken ct)
        {
            Asked.Add(agentId);
            return ValueTask.FromResult<AgentGuest?>(channel is null ? null : new AgentGuest(agentId, Guid.NewGuid(), "vm", os, channel));
        }

        public ValueTask<IReadOnlyList<AgentGuest>> ListAsync(string agentId, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<IGuestChannel?> TryGetByVmAsync(Guid vmId, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeGit(bool ok = true) : IHostGit
    {
        public List<string> Bundled { get; } = [];

        public Task<bool> BundleAsync(string repositoryPath, string bundlePath, TimeSpan timeout, CancellationToken ct)
        {
            Bundled.Add(repositoryPath);
            File.WriteAllText(bundlePath, "bundle-bytes");
            return Task.FromResult(ok);
        }
    }

    private static WhatIfHarnessSettings Settings(Func<WhatIfHarnessSettings, WhatIfHarnessSettings>? tweak = null)
    {
        var s = new WhatIfHarnessSettings { SourceRepoPath = "/host/repo", Models = ["p/model"], RepoPath = "/mnt/ws/repo", MaxTurns = 4 };
        return tweak?.Invoke(s) ?? s;
    }

    private static SandboxCodingHarness Harness(IModelGateway gateway, Guest? guest, WhatIfHarnessSettings settings, FakeGit? git = null) =>
        new(gateway, new Directory(guest), settings, git ?? new FakeGit(), NullLogger<SandboxCodingHarness>.Instance);

    private static IEnumerable<ModelEvent> Tool(string id, string name, string args, long tokens = 10) =>
    [
        new ModelEvent.ToolCallStart(id, name),
        new ModelEvent.ToolCallArgsDelta(id, args[..(args.Length / 2)]),
        new ModelEvent.ToolCallArgsDelta(id, args[(args.Length / 2)..]),
        new ModelEvent.ToolCallEnd(id),
        new ModelEvent.UsageReported(new GatewayTokenUsage(tokens, 0, 0, 0, 0, 0)),
        new ModelEvent.Done(StopReason.ToolUse, "m"),
    ];

    private static IEnumerable<ModelEvent> Text(string text) =>
        [new ModelEvent.TextDelta(text), new ModelEvent.UsageReported(new GatewayTokenUsage(5, 0, 0, 0, 2, 0)), new ModelEvent.Done(StopReason.EndTurn, "m")];

    [Fact]
    public async Task A_task_writes_a_file_runs_a_program_and_finishes_and_the_tokens_are_summed()
    {
        var guest = new Guest { OnExec = cmd => cmd.StartsWith("ls", StringComparison.Ordinal) ? (0, "a.txt\n") : (0, "") };
        var gateway = new ScriptedGateway(
            _ => Tool("1", "write_file", """{"path":"src/a.txt","content":"hello"}"""),
            _ => Tool("2", "shell", """{"argv":["ls","-1"]}""", 20),
            _ => Tool("3", "finish", """{"summary":"done"}""", 30));
        var settings = Settings();

        var result = await Harness(gateway, guest, settings).RunTaskAsync(_request, _ct);

        Assert.True(result.Completed);
        Assert.Equal(60, result.Tokens);
        Assert.Equal("hello", Encoding.UTF8.GetString(guest.Files["/mnt/ws/repo/src/a.txt"]));
        Assert.Contains(guest.Execs, e => e.Argv.SequenceEqual(["mkdir", "-p", "--", "src"]));
        Assert.Contains(guest.Execs, e => e.Cwd == "/mnt/ws/repo" && e.Argv.SequenceEqual(["ls", "-1"]));
        // Every call is made as the system agent, with the fixed tool set and no other.
        Assert.All(gateway.Requests, r => Assert.Equal(WhatIfHarnessSettings.SystemAgentId, r.AgentId));
        Assert.Equal(["shell", "read_file", "write_file", "finish"], gateway.Requests[0].Tools.Select(t => t.Name));
        // The tool result goes back as a tool message that names its call.
        var second = gateway.Requests[1].Messages;
        Assert.Contains(second, m => m.Role == ModelRole.Tool && m.ToolCallId == "1");
        // The task text is the user message; the sandbox id keys the guest.
        Assert.Contains(gateway.Requests[0].Messages, m => m.Role == ModelRole.User && m.Text == "make the thing");
    }

    [Fact]
    public async Task A_reply_with_no_tool_call_ends_the_task_as_done()
    {
        var result = await Harness(new ScriptedGateway(_ => Text("nothing to do")), new Guest(), Settings()).RunTaskAsync(_request, _ct);

        Assert.True(result.Completed);
        Assert.Equal(7, result.Tokens);
    }

    [Fact]
    public async Task The_turn_cap_ends_the_task_as_not_completed_with_a_code()
    {
        var gateway = new ScriptedGateway(_ => Tool("x", "shell", """{"argv":["true"]}"""));

        var result = await Harness(gateway, new Guest(), Settings()).RunTaskAsync(_request, _ct);

        Assert.False(result.Completed);
        Assert.Equal("max_turns", result.FailureCode);
        Assert.Equal(4, gateway.Requests.Count);
    }

    [Fact]
    public async Task A_gateway_failure_ends_the_task_with_a_safe_code_and_no_provider_text()
    {
        var gateway = new ScriptedGateway(_ => [new ModelEvent.Failure("rate_limited", "secret provider text sk-123")]);

        var result = await Harness(gateway, new Guest(), Settings()).RunTaskAsync(_request, _ct);

        Assert.False(result.Completed);
        Assert.Equal("gateway_rate_limited", result.FailureCode);
        Assert.DoesNotContain("sk-", result.FailureCode, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_model_or_no_guest_ends_the_task_without_a_call()
    {
        var gateway = new ScriptedGateway(_ => Text("x"));

        var noModel = await Harness(gateway, new Guest(), Settings(s => s with { Models = [], Route = "" })).RunTaskAsync(_request, _ct);
        var noGuest = await Harness(gateway, null, Settings()).RunTaskAsync(_request, _ct);

        Assert.Equal("no_model", noModel.FailureCode);
        Assert.Equal("no_guest", noGuest.FailureCode);
        Assert.Empty(gateway.Requests);
    }

    [Theory]
    [InlineData("src/a.cs", "src/a.cs")]
    [InlineData("./src//a.cs", "src/a.cs")]
    [InlineData("/etc/passwd", null)]
    [InlineData("../x", null)]
    [InlineData("a/../../x", null)]
    [InlineData("a\\b", null)]
    public void A_path_is_confined_under_the_repository(string input, string? expected) => Assert.Equal(expected, GuestTools.Confined(input));

    [Fact]
    public void Git_internals_are_not_readable_or_writable()
    {
        Assert.Null(GuestTools.Confined(".git/config", forbidGit: true));
        Assert.Null(GuestTools.Confined("a/.GIT/hooks/pre-commit", forbidGit: true));
    }

    [Fact]
    public async Task A_tool_argument_that_climbs_out_or_is_malformed_is_an_error_result_not_an_exception()
    {
        var guest = new Guest();
        var tools = new GuestTools(guest, Settings());

        Assert.Contains("path_invalid", await tools.RunAsync("write_file", """{"path":"../x","content":"y"}""", _ct), StringComparison.Ordinal);
        Assert.Contains("path_invalid", await tools.RunAsync("read_file", """{"path":".git/config"}""", _ct), StringComparison.Ordinal);
        Assert.Contains("cwd_outside_repository", await tools.RunAsync("shell", """{"argv":["ls"],"cwd":"/"}""", _ct), StringComparison.Ordinal);
        Assert.Contains("argv_invalid", await tools.RunAsync("shell", """{"argv":[]}""", _ct), StringComparison.Ordinal);
        Assert.Contains("arguments_not_json", await tools.RunAsync("shell", "{nope", _ct), StringComparison.Ordinal);
        Assert.Contains("unknown_tool", await tools.RunAsync("push", "{}", _ct), StringComparison.Ordinal);
        Assert.Empty(guest.Execs);
        Assert.Empty(guest.Files);
    }

    [Fact]
    public async Task A_missing_file_is_a_refused_result_and_a_present_one_is_read()
    {
        var guest = new Guest();
        guest.Files["/mnt/ws/repo/a.txt"] = "hi"u8.ToArray();
        var tools = new GuestTools(guest, Settings());

        Assert.Contains("\"hi\"", await tools.RunAsync("read_file", """{"path":"a.txt"}""", _ct), StringComparison.Ordinal);
        Assert.Contains("file_refused", await tools.RunAsync("read_file", """{"path":"nope.txt"}""", _ct), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"band\":\"low\"}", ReviewBand.Low)]
    [InlineData("Sure: {\"band\": \"Medium\"} ok", ReviewBand.Medium)]
    [InlineData("{\"band\":\"high\"}", ReviewBand.High)]
    [InlineData("{\"band\":\"approve\"}", ReviewBand.High)]
    [InlineData("looks fine to me", ReviewBand.High)]
    [InlineData("{\"band\":", ReviewBand.High)]
    [InlineData("", ReviewBand.High)]
    public void The_review_band_is_read_and_anything_unreadable_is_high(string text, ReviewBand expected) =>
        Assert.Equal(expected, SandboxCodingHarness.ParseBand(text));

    [Fact]
    public async Task A_review_sends_the_diff_with_no_tools_and_reads_the_band()
    {
        var guest = new Guest { OnExec = cmd => cmd.StartsWith("git diff", StringComparison.Ordinal) ? (0, "+added line\n") : (0, "") };
        var gateway = new ScriptedGateway(_ => Text("{\"band\":\"low\"}"));

        var review = await Harness(gateway, guest, Settings()).ReviewAsync(_request, _ct);

        Assert.Equal(ReviewBand.Low, review.Band);
        Assert.Equal(7, review.Tokens);
        var request = Assert.Single(gateway.Requests);
        Assert.Empty(request.Tools);
        Assert.Contains(request.Messages, m => m.Role == ModelRole.User && m.Text.Contains("+added line", StringComparison.Ordinal));
        Assert.Contains(guest.Execs, e => e.Argv.SequenceEqual(["git", "add", "-A"]));
    }

    [Fact]
    public async Task A_review_that_cannot_be_read_never_approves()
    {
        var failing = new ScriptedGateway(_ => [new ModelEvent.Failure("provider_error", "x")]);
        var noGuest = await Harness(failing, null, Settings()).ReviewAsync(_request, _ct);
        var noModel = await Harness(failing, new Guest(), Settings(s => s with { Models = [] })).ReviewAsync(_request, _ct);
        var gatewayFailed = await Harness(failing, new Guest(), Settings()).ReviewAsync(_request, _ct);

        Assert.Equal(ReviewBand.High, noGuest.Band);
        Assert.Equal(ReviewBand.High, noModel.Band);
        Assert.Equal(ReviewBand.High, gatewayFailed.Band);
    }

    [Fact]
    public async Task Preparing_the_workspace_puts_the_bundle_in_the_guest_and_clones_it_without_a_remote()
    {
        var guest = new Guest { OnExec = cmd => cmd.Contains("rev-parse", StringComparison.Ordinal) ? (128, "") : (0, "") };
        var git = new FakeGit();

        await Harness(new ScriptedGateway(_ => Text("x")), guest, Settings(), git).PrepareWorkspaceAsync(_request, _ct);

        Assert.Equal(["/host/repo"], git.Bundled);
        Assert.Equal("bundle-bytes", Encoding.UTF8.GetString(guest.Files["/mnt/ws/.bazaar-base.bundle"]));
        var commands = guest.Execs.Select(e => string.Join(' ', e.Argv)).ToList();
        Assert.Contains("git clone --quiet /mnt/ws/.bazaar-base.bundle /mnt/ws/repo", commands);
        Assert.Contains("git remote remove origin", commands);
        Assert.Contains("rm -f -- /mnt/ws/.bazaar-base.bundle", commands);
    }

    [Fact]
    public async Task A_checkout_that_is_already_there_is_kept_and_a_missing_source_fails_closed()
    {
        var present = new Guest();
        var git = new FakeGit();
        await Harness(new ScriptedGateway(_ => Text("x")), present, Settings(), git).PrepareWorkspaceAsync(_request, _ct);
        Assert.Empty(git.Bundled);

        var absent = new Guest { OnExec = _ => (128, "") };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Harness(new ScriptedGateway(_ => Text("x")), absent, Settings(s => s with { SourceRepoPath = "" })).PrepareWorkspaceAsync(_request, _ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Harness(new ScriptedGateway(_ => Text("x")), absent, Settings(), new FakeGit(ok: false)).PrepareWorkspaceAsync(_request, _ct));
    }

    [Fact]
    public async Task The_guest_is_looked_up_by_the_sandbox_id()
    {
        var directory = new Directory(new Guest());
        var harness = new SandboxCodingHarness(new ScriptedGateway(_ => Text("x")), directory, Settings(), new FakeGit(), NullLogger<SandboxCodingHarness>.Instance);

        await harness.RunTaskAsync(_request, _ct);

        Assert.Equal([_sandbox.ToString("D")], directory.Asked);
    }

    [Fact]
    public void Settings_read_the_section_and_the_shared_repo_path()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:WhatIf:Harness:SourceRepoPath"] = "/src",
            ["Bazaar:WhatIf:Harness:Models:0"] = "p/a",
            ["Bazaar:WhatIf:Harness:Models:1"] = "p/b",
            ["Bazaar:WhatIf:Harness:MaxTurns"] = "nope",
            ["Bazaar:WhatIf:Harness:ToolTimeout"] = "00:01:00",
            ["Bazaar:WhatIf:Host:RepoPath"] = "/mnt/x/repo/",
        }).Build();

        var s = WhatIfHarnessSettings.From(configuration);

        Assert.Equal("/src", s.SourceRepoPath);
        Assert.Equal(["p/a", "p/b"], s.Models);
        Assert.Equal("p/a", s.EffectiveRoute);
        Assert.Equal(24, s.MaxTurns);
        Assert.Equal(TimeSpan.FromMinutes(1), s.ToolTimeout);
        Assert.Equal("/mnt/x/repo", s.RepoPath);
    }
}
