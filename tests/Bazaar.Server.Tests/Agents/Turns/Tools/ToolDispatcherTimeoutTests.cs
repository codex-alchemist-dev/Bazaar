using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.Tests.Agents.Turns.Tools;

/// <summary>One tool call may not run past <see cref="ToolDispatcherOptions.ToolCallTimeout"/> (doc 06 "Tool calls"; weekly audit Y7).</summary>
public sealed class ToolDispatcherTimeoutTests
{
    private static readonly Guid _agentId = Guid.Parse("0196a6f0-0000-7000-8000-000000000511");
    private static readonly Guid _sessionId = Guid.Parse("0196a6f0-0000-7000-8000-000000000513");
    private static readonly PolicyDecision _allow = new(PolicyOutcome.Allow, PolicyReason.Autonomous);

    private static ToolDispatchRequest Request() =>
        new(_agentId, Guid.NewGuid(), _sessionId, TurnRole.Actor, new ModelToolCall("c1", "gc.post", """{"text":"hi"}"""), false);

    private static (ToolDispatcher Dispatcher, FakeAuditLog Audit) Build(TimeSpan timeout, Func<System.Text.Json.JsonElement, Task<string>> run)
    {
        var audit = new FakeAuditLog();
        var d = new ToolDispatcher(
            new FakeToolRegistry(("gc.post", new FakeTool(run))),
            new FakePolicyEngine(_allow),
            new FakeSessionTaintStore(SessionTaint.Clean),
            new FakeInFlightCallStore(),
            audit,
            TimeProvider.System,
            new ToolDispatcherOptions { ToolCallTimeout = timeout });
        return (d, audit);
    }

    [Fact]
    public async Task A_tool_that_ignores_cancellation_is_abandoned_at_the_timeout_and_the_agent_gets_a_failure_result()
    {
        var never = new TaskCompletionSource<string>();
        var (d, audit) = Build(TimeSpan.FromMilliseconds(150), _ => never.Task);

        var result = await d.InvokeAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal(ToolDispatchOutcome.Executed, result.Outcome);
        Assert.Contains("tool failed", result.ResultJson, StringComparison.Ordinal);
        Assert.Contains(audit.Entries, e => e.Payload.Contains("tool_timeout", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_tool_that_finishes_in_time_is_not_affected()
    {
        var (d, audit) = Build(TimeSpan.FromSeconds(30), _ => Task.FromResult("""{"ok":true}"""));

        var result = await d.InvokeAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal("""{"ok":true}""", result.ResultJson);
        Assert.DoesNotContain(audit.Entries, e => e.Payload.Contains("tool_timeout", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_caller_cancelling_is_still_a_cancellation_not_a_timeout()
    {
        var never = new TaskCompletionSource<string>();
        var (d, _) = Build(TimeSpan.FromMinutes(5), _ => never.Task);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => d.InvokeAsync(Request(), cts.Token));
    }
}
