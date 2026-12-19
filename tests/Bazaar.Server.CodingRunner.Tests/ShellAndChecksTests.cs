using System.Text.Json;
using Bazaar.Contracts.Coding;
using Bazaar.Server.Coding.Checks;
using Bazaar.Server.Coding.Workspace;
using Bazaar.Server.CodingGit;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.CodingRunner.Handlers;
using Bazaar.Server.CodingStore;
using Bazaar.Server.VmMounts.Abstractions;

namespace Bazaar.Server.CodingRunner.Tests;

/// <summary>Tests for the <c>shell</c> and <c>run_checks</c> handlers (doc 17, "Shell and run_checks handlers").</summary>
public sealed class ShellAndChecksTests
{
    private const string _root = "/work/agent-1/wt";
    private const string _wt = "wt-1";

    private sealed class Guests(IGuestChannel channel, bool known = true, bool windows = true) : IGuestWorktreeSource
    {
        public List<GuestOs> Asked { get; } = [];

        public ValueTask<GuestWorktreeTarget?> ResolveAsync(string agentId, string worktreeKey, GuestOs os, CancellationToken cancellationToken)
        {
            Asked.Add(os);
            return os == GuestOs.Windows
                ? ValueTask.FromResult(known && windows && worktreeKey == _wt ? new GuestWorktreeTarget(channel, @"C:\Bazaar\Workspace\wt") : null)
                : ResolveAsync(agentId, worktreeKey, cancellationToken);
        }

        public ValueTask<GuestWorktreeTarget?> ResolveAsync(string agentId, string worktreeKey, CancellationToken cancellationToken) =>
            ValueTask.FromResult(known && worktreeKey == _wt ? new GuestWorktreeTarget(channel, _root) : null);
    }

    private sealed class Subjects(CheckSubject? subject) : ICheckSubjectSource
    {
        public ValueTask<CheckSubject?> ResolveAsync(string agentId, string worktreeKey, CancellationToken cancellationToken) =>
            ValueTask.FromResult(subject);
    }

    private sealed class Store(bool fail = false) : ICheckRunStore
    {
        public List<CheckRunRecord> Rows { get; } = [];

        public ValueTask AppendAsync(CheckRunRecord record, CancellationToken cancellationToken)
        {
            if (fail)
            {
                throw new InvalidOperationException("db down");
            }

            Rows.Add(record);
            return ValueTask.CompletedTask;
        }

        public ValueTask<CheckRunRecord?> GetAsync(Guid id, CancellationToken cancellationToken) => ValueTask.FromResult(Rows.FirstOrDefault(r => r.Id == id));

        public ValueTask<IReadOnlyList<CheckRunRecord>> ListByCommitAsync(string commit, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<CheckRunRecord>>([.. Rows.Where(r => r.Commit == commit)]);
    }

    private sealed class ThrowingChannel : IGuestChannel
    {
        public Task<ExecResult> ExecAsync(ExecRequest req, Func<OutputChunk, Task> onOutput, CancellationToken ct) =>
            throw new IOException("secret-host-detail");

        public Task PutFileAsync(string guestPath, Stream content, string sha256, CancellationToken ct) => throw new NotSupportedException();

        public Task GetFileAsync(string guestPath, Stream sink, CancellationToken ct) => throw new NotSupportedException();
    }

    private static CodingToolCall Call(string tool, string json = "{}", string? worktree = _wt) =>
        new("agent-1", "session-1", tool, JsonElement.Parse(json), Role: ToolSessionRole.Actor, Taint: SessionTaint.None, WorktreeKey: worktree);

    private static JsonElement Root(CodingToolOutput o) => JsonElement.Parse(o.Output);

    private static readonly string[] _ls = ["ls"];
    private static readonly string[] _build = ["dotnet", "build"];
    private static readonly string[] _test = ["dotnet", "test"];

    private const string _vsSummary = "Passed!  - Failed:     0, Passed:    12, Skipped:     1, Total:    13, Duration: 3 s\n";

    private static CheckSubject Subject(IReadOnlyList<ChangedFile>? files = null, int? baseCount = 13, params CheckCommand[] commands) =>
        new("abc1234", "base123", baseCount, 0,
            commands.Length > 0 ? commands : [new CheckCommand("build", CheckToolKind.Build, _build), new CheckCommand("test", CheckToolKind.Test, _test)],
            files ?? []);

    private static InMemoryGuestChannel PassingChannel()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(_build, 0, ("stdout", "Build succeeded.\n"));
        channel.ScriptExit(_test, 0, ("stdout", _vsSummary));
        return channel;
    }

    private static CodingToolRunner RunnerFor(ICodingToolHandler handler, PermissionOutcome outcome, out InMemoryToolCallTrace trace)
    {
        trace = new InMemoryToolCallTrace();
        var gate = new ToolPermissionGate(
            new FakeGenericToolPolicy(_ => new GenericPolicyDecision(outcome, "test policy")),
            trace,
            new InMemoryAgentFreeze(),
            new CodingPermissionOptions());
        return new CodingToolRunner([handler], new ToolCallOutcomeRecorder(gate, trace), new WorktreeLocks());
    }

    // ---- shell -------------------------------------------------------------------------------------------------------

    private static string[] Sh(string command) => ["/bin/bash", "-c", command];

    private static string[] WinSh(string command) => ["cmd.exe", "/d", "/s", "/c", command];

    private static string[] Pwsh(string command) => ["pwsh.exe", "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", command];

    private static readonly string[] _wherePwsh = ["cmd.exe", "/d", "/s", "/c", "where pwsh.exe"];

    private static ShellToolHandler Shell(IGuestChannel channel, ShellToolOptions? options = null) => new(new Guests(channel), options);

    [Fact]
    public async Task Shell_runs_in_the_guest_worktree_and_returns_a_structured_untrusted_result()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(Sh("ls -la"), 0, ("stdout", "a.txt\n"), ("stderr", "warn\n"));

        var output = await Shell(channel).ExecuteAsync(Call("shell", """{"command":"ls -la","cwd":"src/./app"}"""), TestContext.Current.CancellationToken);

        Assert.Equal(0, output.Outcome.ExitCode);
        var json = Root(output);
        Assert.Equal(0, json.GetProperty("exit_code").GetInt32());
        Assert.Equal("a.txt\n", json.GetProperty("stdout").GetString());
        Assert.Equal("warn\n", json.GetProperty("stderr").GetString());
        Assert.True(json.GetProperty("output_is_untrusted").GetBoolean());
        var request = Assert.Single(channel.Requests);
        Assert.Equal(_root + "/src/app", request.Cwd);
        Assert.Empty(request.Env);
        Assert.Equal(Sh("ls -la"), request.Argv);
    }

    [Fact]
    public async Task Shell_vm_windows_runs_in_the_windows_target_with_a_backslash_cwd()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(_wherePwsh, 0);
        channel.ScriptExit(Pwsh("dir"), 0, ("stdout", "ok\n"));
        var guests = new Guests(channel);

        var output = await new ShellToolHandler(guests).ExecuteAsync(Call("shell", """{"command":"dir","cwd":"src/app","vm":"windows"}"""), TestContext.Current.CancellationToken);

        Assert.Equal(0, output.Outcome.ExitCode);
        Assert.Equal([GuestOs.Windows], guests.Asked);
        var request = channel.Requests[^1];
        Assert.Equal(@"C:\Bazaar\Workspace\wt\src\app", request.Cwd);
        Assert.Equal(Pwsh("dir"), request.Argv);
        Assert.Equal(["PATH"], request.Env.Keys);
    }

    [Fact]
    public async Task Shell_vm_windows_falls_back_to_cmd_when_pwsh_is_missing_and_probes_once()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(_wherePwsh, 1);
        channel.ScriptExit(WinSh("dir"), 0, ("stdout", "ok\n"));
        var shell = new ShellToolHandler(new Guests(channel));
        var call = Call("shell", """{"command":"dir","vm":"windows"}""");

        var first = await shell.ExecuteAsync(call, TestContext.Current.CancellationToken);
        var second = await shell.ExecuteAsync(call, TestContext.Current.CancellationToken);

        Assert.Equal(0, first.Outcome.ExitCode);
        Assert.Equal(0, second.Outcome.ExitCode);
        Assert.Equal(1, channel.Requests.Count(r => r.Argv.SequenceEqual(_wherePwsh)));
        Assert.Equal(WinSh("dir"), channel.Requests[^1].Argv);
    }

    [Fact]
    public async Task Shell_without_vm_stays_on_linux()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(Sh("ls"), 0);
        var guests = new Guests(channel);

        await new ShellToolHandler(guests).ExecuteAsync(Call("shell", """{"command":"ls"}"""), TestContext.Current.CancellationToken);

        Assert.Equal([GuestOs.Linux], guests.Asked);
    }

    [Fact]
    public async Task Shell_vm_windows_without_a_windows_guest_is_guest_unavailable_and_runs_nothing()
    {
        var channel = new InMemoryGuestChannel();

        var output = await new ShellToolHandler(new Guests(channel, windows: false)).ExecuteAsync(Call("shell", """{"command":"dir","vm":"windows"}"""), TestContext.Current.CancellationToken);

        Assert.Equal(ShellToolHandler.GuestUnavailableExitCode, output.Outcome.ExitCode);
        Assert.Contains("guest_unavailable", output.Output);
        Assert.Empty(channel.Requests);
    }

    [Fact]
    public async Task Shell_refuses_an_unknown_vm_and_a_windows_cwd_escape()
    {
        var channel = new InMemoryGuestChannel();
        var shell = Shell(channel);

        var unknown = await shell.ExecuteAsync(Call("shell", """{"command":"ls","vm":"macos"}"""), TestContext.Current.CancellationToken);
        var escape = await shell.ExecuteAsync(Call("shell", """{"command":"dir","vm":"windows","cwd":"..\\x"}"""), TestContext.Current.CancellationToken);

        Assert.NotEqual(0, unknown.Outcome.ExitCode);
        Assert.NotEqual(0, escape.Outcome.ExitCode);
        Assert.Empty(channel.Requests);
    }

    [Fact]
    public async Task Shell_nonzero_exit_is_reported_not_hidden()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(Sh("false"), 3);

        var output = await Shell(channel).ExecuteAsync(Call("shell", """{"command":"false"}"""), TestContext.Current.CancellationToken);

        Assert.Equal(3, output.Outcome.ExitCode);
    }

    [Fact]
    public async Task Shell_timeout_is_never_a_pass_even_with_exit_zero()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptTimeout(Sh("sleep 99"), 0);

        var output = await Shell(channel).ExecuteAsync(Call("shell", """{"command":"sleep 99","timeout_seconds":1}"""), TestContext.Current.CancellationToken);

        Assert.True(output.Outcome.TimedOut);
        Assert.NotEqual(0, output.Outcome.ExitCode);
        Assert.True(Root(output).GetProperty("timed_out").GetBoolean());
    }

    [Fact]
    public async Task Shell_host_side_timeout_stops_a_hung_guest_and_keeps_partial_output()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptHang(Sh("hang"), ("stdout", "partial\n"));
        var options = new ShellToolOptions { DefaultTimeout = TimeSpan.FromMilliseconds(100), MaxTimeout = TimeSpan.FromMinutes(1) };

        var output = await Shell(channel, options).ExecuteAsync(Call("shell", """{"command":"hang"}"""), TestContext.Current.CancellationToken);

        Assert.True(output.Outcome.TimedOut);
        Assert.Equal("partial\n", Root(output).GetProperty("stdout").GetString());
    }

    [Fact]
    public async Task Shell_caps_output_and_says_so()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(Sh("big"), 0, ("stdout", new string('x', 5_000)));
        var options = new ShellToolOptions { OutputCap = 1_024 };

        var output = await Shell(channel, options).ExecuteAsync(Call("shell", """{"command":"big"}"""), TestContext.Current.CancellationToken);

        var json = Root(output);
        Assert.Equal(1_024, json.GetProperty("stdout").GetString()!.Length);
        Assert.True(json.GetProperty("output_truncated").GetBoolean());
    }

    [Fact]
    public async Task Shell_redacts_secret_shapes_from_output()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(Sh("env"), 0, ("stdout", "ghp_abcdefghijklmnopqrstuvwxyz0123456789\nAPI_KEY=hunter2hunter2\n-----BEGIN RSA PRIVATE KEY-----\nMIIE\n-----END RSA PRIVATE KEY-----\n"));

        var output = await Shell(channel).ExecuteAsync(Call("shell", """{"command":"env"}"""), TestContext.Current.CancellationToken);

        var stdout = Root(output).GetProperty("stdout").GetString()!;
        Assert.DoesNotContain("ghp_", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("MIIE", stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("echo hi; rm -rf /")]
    [InlineData("echo $(whoami) `id` a|b a&&b >x")]
    public async Task Shell_passes_the_whole_command_line_to_the_terminal_as_one_argument(string command)
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(Sh(command), 0);

        var output = await Shell(channel).ExecuteAsync(Call("shell", JsonSerializer.Serialize(new { command })), TestContext.Current.CancellationToken);

        Assert.Equal(0, output.Outcome.ExitCode);
        Assert.Equal(Sh(command), Assert.Single(channel.Requests).Argv);
    }

    [Theory]
    [InlineData("""{"argv":["ls"]}""")]
    [InlineData("""{"command":["ls"]}""")]
    [InlineData("""{"command":""}""")]
    [InlineData("""{"command":"ls\u0000id"}""")]
    [InlineData("""{"command":"ls","env":{"A":"b"}}""")]
    [InlineData("""{"command":"ls","timeout_seconds":0}""")]
    [InlineData("""{"command":"ls","timeout_seconds":99999}""")]
    public async Task Shell_malformed_arguments_run_nothing(string json)
    {
        var channel = new InMemoryGuestChannel();

        var output = await Shell(channel).ExecuteAsync(Call("shell", json), TestContext.Current.CancellationToken);

        Assert.Equal(64, output.Outcome.ExitCode);
        Assert.Empty(channel.Requests);
    }

    [Theory]
    [InlineData("../etc")]
    [InlineData("/etc")]
    [InlineData("a/../../b")]
    [InlineData("C:\\Windows")]
    public async Task Shell_path_jail_refuses_cwd_that_leaves_the_worktree(string cwd)
    {
        var channel = new InMemoryGuestChannel();
        var json = JsonSerializer.Serialize(new { command = "ls", cwd });

        var output = await Shell(channel).ExecuteAsync(Call("shell", json), TestContext.Current.CancellationToken);

        Assert.Equal(64, output.Outcome.ExitCode);
        Assert.Equal("path_escape", Root(output).GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(channel.Requests);
    }

    [Fact]
    public async Task Shell_without_a_held_worktree_is_refused()
    {
        var channel = new InMemoryGuestChannel();

        var unknown = await new ShellToolHandler(new Guests(channel, known: false)).ExecuteAsync(Call("shell", """{"command":"ls"}"""), TestContext.Current.CancellationToken);
        var none = await Shell(channel).ExecuteAsync(Call("shell", """{"command":"ls"}""", worktree: null), TestContext.Current.CancellationToken);

        Assert.Equal(64, unknown.Outcome.ExitCode);
        Assert.Equal(64, none.Outcome.ExitCode);
        Assert.Empty(channel.Requests);
    }

    [Fact]
    public async Task Shell_cancellation_stops_the_guest_and_is_rethrown()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptHang(Sh("hang"));
        using var cts = new CancellationTokenSource();
        var task = Shell(channel).ExecuteAsync(Call("shell", """{"command":"hang"}"""), cts.Token);
        while (channel.ActiveExecutions == 0)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(0, channel.ActiveExecutions);
    }

    [Fact]
    public async Task Shell_guest_fault_is_an_error_with_no_detail()
    {
        var output = await Shell(new ThrowingChannel()).ExecuteAsync(Call("shell", """{"command":"ls"}"""), TestContext.Current.CancellationToken);

        Assert.Equal(1, output.Outcome.ExitCode);
        Assert.Equal("guest_unavailable", Root(output).GetProperty("error").GetProperty("code").GetString());
        Assert.DoesNotContain("secret-host-detail", output.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shell_denied_gate_never_reaches_the_guest()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(Sh("ls"), 0);
        var runner = RunnerFor(Shell(channel), PermissionOutcome.Deny, out _);

        var result = await runner.RunAsync(Call("shell", """{"command":"ls"}"""), TestContext.Current.CancellationToken);

        Assert.Equal(CodingToolStatus.Denied, result.Status);
        Assert.Empty(channel.Requests);
    }

    [Fact]
    public async Task Shell_cancellation_through_the_runner_is_recorded_and_not_a_success()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptHang(Sh("hang"));
        var runner = RunnerFor(Shell(channel), PermissionOutcome.Allow, out var trace);
        using var cts = new CancellationTokenSource();
        var task = runner.RunAsync(Call("shell", """{"command":"hang"}"""), cts.Token).AsTask();
        while (channel.ActiveExecutions == 0)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        var row = trace.Rows.Single(r => r.Tool == "shell");
        Assert.NotEqual(ToolCallStatus.Succeeded, row.Status);
        Assert.NotEqual(ToolCallStatus.Unknown, row.Status);
    }

    // ---- run_checks --------------------------------------------------------------------------------------------------

    private static RunChecksToolHandler Checks(IGuestChannel channel, CheckSubject? subject, Store store, RunChecksToolOptions? options = null) =>
        new(new Subjects(subject), new Guests(channel), store, new Bazaar.Server.Verification.Rules.ChangeRules(), options);

    [Fact]
    public async Task Checks_pass_records_a_pass_with_per_tool_exit_codes_and_counts()
    {
        var store = new Store();

        var output = await Checks(PassingChannel(), Subject(), store).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);

        Assert.Equal(0, output.Outcome.ExitCode);
        var row = Assert.Single(store.Rows);
        Assert.Equal(CheckVerdict.Pass, row.Verdict);
        Assert.Equal(0, row.BuildExitCode);
        Assert.Equal(12, row.TestsPassed);
        Assert.Equal(1, row.TestsSkipped);
        Assert.Equal(0, row.ToolExitCodes!["build"]);
        Assert.Equal(0, row.ToolExitCodes["test"]);
        Assert.Equal("pass", Root(output).GetProperty("verdict").GetString());
    }

    [Fact]
    public async Task Checks_arguments_are_a_closed_empty_schema()
    {
        var store = new Store();

        var output = await Checks(PassingChannel(), Subject(), store).ExecuteAsync(Call("run_checks", """{"commands":[["rm","-rf","/"]]}"""), TestContext.Current.CancellationToken);

        Assert.Equal(64, output.Outcome.ExitCode);
        Assert.Empty(store.Rows);
    }

    [Fact]
    public async Task Checks_build_failure_is_fail_and_skips_the_tests()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(_build, 1, ("stdout", "error CS1002"));
        var store = new Store();

        var output = await Checks(channel, Subject(), store).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);

        Assert.Equal(1, output.Outcome.ExitCode);
        var row = Assert.Single(store.Rows);
        Assert.Equal(CheckVerdict.Fail, row.Verdict);
        Assert.Equal(1, row.BuildExitCode);
        Assert.Null(row.ToolExitCodes!["test"]);
        Assert.Single(channel.Requests);
    }

    [Fact]
    public async Task Checks_failing_test_tool_is_fail()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(_build, 0);
        channel.ScriptExit(_test, 1, ("stdout", "Failed!  - Failed:     2, Passed:    10, Skipped:     1, Total:    13\n"));
        var store = new Store();

        await Checks(channel, Subject(), store).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);

        var row = Assert.Single(store.Rows);
        Assert.Equal(CheckVerdict.Fail, row.Verdict);
        Assert.Equal(2, row.TestsFailed);
    }

    [Fact]
    public async Task Checks_timeout_is_error_never_pass()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(_build, 0);
        channel.ScriptTimeout(_test, 0);
        var store = new Store();

        var output = await Checks(channel, Subject(), store).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);

        var row = Assert.Single(store.Rows);
        Assert.Equal(CheckVerdict.Error, row.Verdict);
        Assert.Null(row.ToolExitCodes!["test"]);
        Assert.True(output.Outcome.TimedOut);
        Assert.NotEqual(0, output.Outcome.ExitCode);
    }

    [Fact]
    public async Task Checks_guest_fault_is_error()
    {
        var store = new Store();

        await Checks(new ThrowingChannel(), Subject(), store).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);

        Assert.Equal(CheckVerdict.Error, Assert.Single(store.Rows).Verdict);
    }

    [Fact]
    public async Task Checks_fake_success_flags_fail_the_run_and_are_recorded()
    {
        var files = new List<ChangedFile>
        {
            new("tests/FooTests.cs", ChangeKind.Modified, "[Fact]\npublic void A() { Assert.True(true); }\n", "[Fact]\n[Ignore(\"later\")]\npublic void A() { }\n"),
        };
        var store = new Store();

        var output = await Checks(PassingChannel(), Subject(files), store).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);

        var row = Assert.Single(store.Rows);
        Assert.Equal(CheckVerdict.Fail, row.Verdict);
        Assert.Contains(CheckFlag.SkipAdded, row.Flags);
        Assert.Contains(CheckFlag.AssertionRemoved, row.Flags);
        Assert.Contains(CheckFlag.TestFileChanged, row.Flags);
        Assert.Equal(1, output.Outcome.ExitCode);
    }

    [Fact]
    public async Task Checks_test_file_change_alone_is_flagged_but_does_not_fail()
    {
        var files = new List<ChangedFile> { new("tests/FooTests.cs", ChangeKind.Modified, "[Fact] void A() { Assert.True(x); }", "[Fact] void A() { Assert.True(x); }\n// c") };
        var store = new Store();

        await Checks(PassingChannel(), Subject(files), store).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);

        var row = Assert.Single(store.Rows);
        Assert.Equal(CheckVerdict.Pass, row.Verdict);
        Assert.Equal([CheckFlag.TestFileChanged], row.Flags);
    }

    [Fact]
    public async Task Checks_test_count_drop_is_fail()
    {
        var store = new Store();

        await Checks(PassingChannel(), Subject(baseCount: 20), store).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);

        var row = Assert.Single(store.Rows);
        Assert.Equal(CheckVerdict.Fail, row.Verdict);
        Assert.Contains(CheckFlag.TestCountDropped, row.Flags);
    }

    [Fact]
    public async Task Checks_unreadable_test_counts_with_a_base_count_are_error()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(_build, 0);
        channel.ScriptExit(_test, 0, ("stdout", "all good, trust me\n"));
        var store = new Store();

        await Checks(channel, Subject(), store).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);

        Assert.Equal(CheckVerdict.Error, Assert.Single(store.Rows).Verdict);
    }

    [Fact]
    public async Task Checks_reads_the_testing_platform_summary_block()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(_build, 0);
        channel.ScriptExit(_test, 0, ("stdout", "Test run summary: Passed!\n  total: 13\n  failed: 0\n  succeeded: 12\n  skipped: 1\n"));
        var store = new Store();

        await Checks(channel, Subject(), store).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);

        var row = Assert.Single(store.Rows);
        Assert.Equal(CheckVerdict.Pass, row.Verdict);
        Assert.Equal(12, row.TestsPassed);
    }

    [Fact]
    public async Task Checks_counts_that_do_not_add_up_are_unreadable()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(_build, 0);
        channel.ScriptExit(_test, 0, ("stdout", "Passed!  - Failed:     0, Passed:    99, Skipped:     0, Total:    13\n"));
        var store = new Store();

        await Checks(channel, Subject(), store).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);

        Assert.Equal(CheckVerdict.Error, Assert.Single(store.Rows).Verdict);
    }

    [Fact]
    public async Task Checks_store_failure_claims_no_verdict()
    {
        var output = await Checks(PassingChannel(), Subject(), new Store(fail: true)).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);

        Assert.Equal(1, output.Outcome.ExitCode);
        Assert.Equal("check_run_not_recorded", Root(output).GetProperty("error").GetProperty("code").GetString());
        Assert.DoesNotContain("\"verdict\"", output.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Checks_cancellation_appends_an_error_row_and_rethrows()
    {
        var channel = new InMemoryGuestChannel();
        channel.ScriptExit(_build, 0);
        channel.ScriptHang(_test);
        var store = new Store();
        using var cts = new CancellationTokenSource();
        var task = Checks(channel, Subject(), store).ExecuteAsync(Call("run_checks"), cts.Token);
        while (channel.Requests.Count < 2)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        var row = Assert.Single(store.Rows);
        Assert.Equal(CheckVerdict.Error, row.Verdict);
        Assert.Equal(0, row.ToolExitCodes!["build"]);
        Assert.Null(row.ToolExitCodes["test"]);
    }

    [Fact]
    public async Task Checks_without_a_valid_configuration_run_nothing()
    {
        var channel = PassingChannel();
        var store = new Store();
        var noBuild = Subject(commands: new CheckCommand("test", CheckToolKind.Test, _test));
        var empty = new CheckSubject("c", null, null, 0, [], []);

        var a = await Checks(channel, null, store).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);
        var b = await Checks(channel, noBuild, store).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);
        var c = await Checks(channel, empty, store).ExecuteAsync(Call("run_checks"), TestContext.Current.CancellationToken);

        Assert.All(new[] { a, b, c }, o => Assert.Equal(1, o.Outcome.ExitCode));
        Assert.Empty(channel.Requests);
        Assert.Empty(store.Rows);
    }

    [Fact]
    public async Task Checks_denied_gate_never_runs()
    {
        var channel = PassingChannel();
        var store = new Store();
        var runner = RunnerFor(Checks(channel, Subject(), store), PermissionOutcome.Deny, out _);

        var result = await runner.RunAsync(Call("run_checks"), TestContext.Current.CancellationToken);

        Assert.Equal(CodingToolStatus.Denied, result.Status);
        Assert.Empty(channel.Requests);
        Assert.Empty(store.Rows);
    }

    [Fact]
    public void Handlers_declare_the_documented_capability_classes()
    {
        var shell = Shell(new InMemoryGuestChannel());
        var checks = Checks(new InMemoryGuestChannel(), Subject(), new Store());

        Assert.Equal(("shell", ToolCapabilityClass.Exec), (shell.Name, shell.CapabilityClass));
        Assert.Equal(("run_checks", ToolCapabilityClass.Read), (checks.Name, checks.CapabilityClass));
        Assert.True(shell.WritesWorktree);
        Assert.True(checks.WritesWorktree);
    }
}
