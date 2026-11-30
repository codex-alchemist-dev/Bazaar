using System.Text.Json;
using Bazaar.Server.ReaderSessions;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Twin;
using Bazaar.Server.Twin.Prose;

namespace Bazaar.Server.Twin.Tests;

/// <summary>The Twin prose seam running through the reader-session port (doc 25 WP4 on doc 15 WP5).</summary>
public sealed class ReaderTwinProseWriterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ReaderRequest Request() => new(
        "Summarise the project.",
        [new ReaderDataBlock("dependency:Npgsql", "repo_file", TwinTrust.AgentVerified, "Npgsql 1.0.0")]);

    [Fact]
    public async Task Round_trip_returns_the_reply_that_the_ref_validator_then_checks()
    {
        var reply = JsonSerializer.Serialize(new[]
        {
            new Dictionary<string, string> { ["text"] = "Bazaar uses Npgsql.", ["source_ref"] = "twin_fact:dependency:Npgsql" },
            new Dictionary<string, string> { ["text"] = "Invented claim.", ["source_ref"] = "twin_fact:dependency:Nothing" },
        });
        var runner = new FakeRunner(request => Completed(request, reply));

        var text = await new ReaderTwinProseWriter(runner, "agent-twin", "route/cheap")
            .CompleteAsync(TwinProsePrompt.Build(Request()), Ct);

        var draft = TwinReplyParser.Parse(text);
        Assert.Equal(2, draft.Sentences.Count);
        Assert.Equal("twin_fact:dependency:Npgsql", draft.Sentences[0].SourceRef);
        var call = Assert.Single(runner.Seen);
        Assert.Equal("agent-twin", call.AgentId);
        Assert.Equal("route/cheap", call.ModelPolicyKey);
        Assert.Contains(TwinProsePrompt.FactsOpen, call.Input.Text);
    }

    [Fact]
    public async Task The_session_is_plain_text_hard_tainted_and_runs_without_a_schema()
    {
        var runner = new FakeRunner(request => Completed(request, "ok"));
        await new ReaderTwinProseWriter(runner, "agent-twin", "route/cheap").CompleteAsync("prompt", Ct);

        var request = Assert.Single(runner.Seen);
        Assert.Null(request.HandoverSchemaId);
        Assert.Equal(ContentTrust.External, request.Input.Trust);
        Assert.Single(request.Input.SourceRefs);
        Assert.Null(request.RequestedTools);
        Assert.Null(request.RequestedCredentials);
    }

    [Fact]
    public async Task A_model_failure_becomes_an_exception_in_the_step()
    {
        var runner = new FakeRunner(request =>
            new ReaderSessionResult.ModelFailed(Guid.NewGuid(), Taint(), request.Input.SourceRefs, "The gateway failed: quota_exceeded."));
        var writer = new ReaderTwinProseWriter(runner, "agent-twin", "route/cheap");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CompleteAsync("prompt", Ct));
        Assert.Contains("quota_exceeded", ex.Message);
    }

    [Fact]
    public async Task A_refused_session_throws()
    {
        var runner = new FakeRunner(request =>
            new ReaderSessionResult.Refused(Guid.NewGuid(), Taint(), request.Input.SourceRefs, ReaderRefusalReason.BlankInput));
        var writer = new ReaderTwinProseWriter(runner, "agent-twin", "route/cheap");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CompleteAsync("   ", Ct));
        Assert.Contains("BlankInput", ex.Message);
    }

    [Fact]
    public void Blank_agent_or_route_is_rejected_at_construction()
    {
        var runner = new FakeRunner(request => Completed(request, "ok"));
        Assert.Throws<ArgumentException>(() => new ReaderTwinProseWriter(runner, " ", "r"));
        Assert.Throws<ArgumentException>(() => new ReaderTwinProseWriter(runner, "a", ""));
    }

    private static SessionTaint Taint() => new(TaintState.Hard, []);

    private static ReaderSessionResult.Completed Completed(ReaderSessionRequest request, string text) =>
        new ReaderSessionResult.Completed(Guid.NewGuid(), Taint(), request.Input.SourceRefs, text, null);

    private sealed class FakeRunner(Func<ReaderSessionRequest, ReaderSessionResult> reply) : IReaderSessionRunner
    {
        public List<ReaderSessionRequest> Seen { get; } = [];

        public Task<ReaderSessionResult> RunAsync(ReaderSessionRequest request, CancellationToken ct)
        {
            Seen.Add(request);
            return Task.FromResult(reply(request));
        }
    }
}
