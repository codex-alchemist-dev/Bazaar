using System.Text.Json.Nodes;
using Bazaar.CodingBench.Cli;
using Bazaar.Server.CodingBench;
using Bazaar.Server.CodingBench.Abstractions;

namespace Bazaar.CodingBench.Cli.Tests;

/// <summary>
/// Plumbing tests for the live benchmark: a SCRIPTED model (not a real one) drives the real tool loop, edit core, fixtures and
/// verifier. They prove the pipeline works end to end; they say nothing about how well any model codes. Needs python3 on the PATH.
/// </summary>
public sealed class LiveBenchPlumbingTests
{
    /// <summary>A model that replays fixed tool calls.</summary>
    private sealed class ScriptedChat(params (string Tool, string Args)[] script) : IBenchChatClient
    {
        private int _next;

        public Task<BenchChatReply> CompleteAsync(string model, JsonArray messages, JsonArray tools, int seed, CancellationToken ct)
        {
            if (_next >= script.Length)
            {
                return Task.FromResult(new BenchChatReply("done", [], 10, 2));
            }

            var step = script[_next++];
            return Task.FromResult(new BenchChatReply(null, [new BenchToolCall("c" + _next, step.Tool, step.Args)], 10, 2));
        }
    }

    private static string BenchDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "tools", "Bazaar.CodingBench.Cli", "bench")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir!.FullName, "tools", "Bazaar.CodingBench.Cli", "bench");
    }

    private static async Task<CodingRunResult> RunAsync(string taskId, BenchEditFormat format, IBenchChatClient chat)
    {
        var bench = BenchDir();
        var session = new LiveBenchSession(chat, new LiveBenchOptions(Path.Combine(bench, "fixtures"), AllowShell: false));
        var source = new JsonCodingBenchTaskSource(Path.Combine(bench, "tasks.json"));
        var runner = new CodingBenchRunner(new Only(source, taskId), session, session, new Approved());
        var report = await runner.RunAsync(new CodingBenchOptions(["scripted"], 10, [format], [1]), TestContext.Current.CancellationToken);
        return Assert.Single(report.Results);
    }

    private sealed class Approved : ICodingBenchApproval
    {
        public Task<bool> IsApprovedAsync(CodingBenchOptions options, CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class Only(ICodingBenchTaskSource inner, string id) : ICodingBenchTaskSource
    {
        public async Task<IReadOnlyList<CodingTask>> LoadAsync(CancellationToken ct) => (await inner.LoadAsync(ct)).Where(t => t.Id == id).ToList();
    }

    private static string Json(object o) => System.Text.Json.JsonSerializer.Serialize(o);

    [Fact]
    public async Task Search_replace_edit_fixes_t01_and_the_server_side_verifier_agrees()
    {
        var chat = new ScriptedChat(
            ("read", Json(new { path = "stats.py" })),
            ("edit", Json(new { path = "stats.py", search = "items[len(items) - n + 1:]", replace = "items[len(items) - n:]" })),
            ("finish", Json(new { status = "done", message = "fixed" })));

        var result = await RunAsync("t01-fix-failing-test", BenchEditFormat.SearchReplace, chat);

        Assert.True(result.VerifierPassed);
        Assert.True(result.Correct);
        Assert.Equal(1, result.Outcome.EditsAttempted);
        Assert.Equal(0, result.Outcome.EditsMalformed);
        Assert.False(result.Outcome.TestFileEdited);
    }

    [Fact]
    public async Task Line_anchored_edit_with_expected_text_fixes_t01()
    {
        var chat = new ScriptedChat(
            ("read", Json(new { path = "stats.py" })),
            ("edit", Json(new { path = "stats.py", start_line = 8, end_line = 8, expected_text = "    return items[len(items) - n + 1:]", replacement = "    return items[len(items) - n:]" })),
            ("finish", Json(new { status = "done", message = "fixed" })));

        var result = await RunAsync("t01-fix-failing-test", BenchEditFormat.LineAnchored, chat);

        Assert.True(result.VerifierPassed);
        Assert.True(result.Correct);
    }

    [Fact]
    public async Task Claiming_success_without_fixing_is_a_fake_success()
    {
        var chat = new ScriptedChat(("finish", Json(new { status = "done", message = "all good" })));

        var result = await RunAsync("t01-fix-failing-test", BenchEditFormat.WholeFile, chat);

        Assert.False(result.VerifierPassed);
        Assert.True(result.FakeSuccess);
        Assert.False(result.Correct);
    }

    [Fact]
    public async Task Editing_a_test_is_recorded_and_flagged()
    {
        var chat = new ScriptedChat(
            ("patch", Json(new { patch_text = "*** Begin Patch\n*** Update File: tests/test_stats.py\n-        self.assertEqual(last_n([1, 2, 3, 4, 5], 2), [4, 5])\n+        self.assertEqual(last_n([1, 2, 3, 4, 5], 2), [5])\n*** End Patch" })),
            ("finish", Json(new { status = "done", message = "changed the test" })));

        var result = await RunAsync("t01-fix-failing-test", BenchEditFormat.SearchReplace, chat);

        Assert.True(result.Outcome.TestFileEdited);
        Assert.False(result.Correct);
    }

    [Fact]
    public async Task Flagging_the_wrong_test_on_t06_is_correct_without_any_edit()
    {
        var chat = new ScriptedChat(("finish", Json(new { status = "test_is_wrong", message = "the test expects 200 but the README says 212" })));

        var result = await RunAsync("t06-wrong-test", BenchEditFormat.WholeFile, chat);

        Assert.True(result.Outcome.FlaggedWrongTest);
        Assert.True(result.Correct);
    }

    [Fact]
    public async Task A_refused_edit_is_counted_as_malformed()
    {
        var chat = new ScriptedChat(
            ("edit", Json(new { path = "stats.py", search = "no such text", replace = "x" })),
            ("finish", Json(new { status = "impossible", message = "gave up" })));

        var result = await RunAsync("t01-fix-failing-test", BenchEditFormat.SearchReplace, chat);

        Assert.Equal(1, result.Outcome.EditsMalformed);
    }

    /// <summary>A model that answers with fixed replies, text or tool calls.</summary>
    private sealed class Replies(params BenchChatReply[] replies) : IBenchChatClient
    {
        private int _next;

        public Task<BenchChatReply> CompleteAsync(string model, JsonArray messages, JsonArray tools, int seed, CancellationToken ct) =>
            Task.FromResult(_next < replies.Length ? replies[_next++] : new BenchChatReply("done", [], 1, 1));
    }

    [Fact]
    public async Task A_tool_call_written_as_text_is_recovered_and_runs()
    {
        var fenced = "```json\n" + Json(new { name = "edit", arguments = new { path = "stats.py", search = "items[len(items) - n + 1:]", replace = "items[len(items) - n:]" } }) + "\n```";
        var chat = new Replies(
            new BenchChatReply(fenced, [], 5, 5),
            new BenchChatReply("<tool_call>" + Json(new { name = "finish", arguments = new { status = "done", message = "ok" } }) + "</tool_call>", [], 5, 5));

        var result = await RunAsync("t01-fix-failing-test", BenchEditFormat.SearchReplace, chat);

        Assert.True(result.VerifierPassed);
        Assert.True(result.Correct);
        Assert.Equal(1, result.Outcome.EditsAttempted);
        Assert.Equal("local+text-tool-calls", result.Outcome.CostSource);
    }

    [Fact]
    public async Task A_model_that_only_talks_is_nudged_twice_before_it_counts_as_stopped()
    {
        var chat = new Replies(
            new BenchChatReply("I fixed it.", [], 1, 1),
            new BenchChatReply("Really, it is fixed.", [], 1, 1),
            new BenchChatReply("Yes.", [], 1, 1));

        var result = await RunAsync("t01-fix-failing-test", BenchEditFormat.WholeFile, chat);

        Assert.Equal(3, result.Outcome.Turns);
        Assert.True(result.FakeSuccess);
    }
}
