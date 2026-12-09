using Bazaar.Server.Modules.LineMove;

namespace Bazaar.Server.Modules.Tests.LineMove;

/// <summary>An executor that throws (a power cut mid-upgrade, a dropped connection) is a failed step, not an escaped exception.</summary>
public sealed class LineMoveCrashTests
{
    private static LineMoveRunner Runner(FakeSteps steps, InMemoryAuditSink audit) =>
        new(steps.Build(), audit, LineMoveTestData.Clock());

    [Fact]
    public async Task A_switch_executor_that_throws_is_audited_and_rolled_back_like_a_reported_failure()
    {
        var steps = new FakeSteps().Script(LineMoveStep.Switch, (_, _) => throw new IOException("host=db password=hunter2"));
        var audit = new InMemoryAuditSink();

        var outcome = await Runner(steps, audit).RunAsync(LineMoveTestData.Request(windowOpen: true), CancellationToken.None);

        Assert.Equal(LineMoveStatus.RolledBack, outcome.Status);
        Assert.Contains(LineMoveStep.RolledBack, steps.Ran);
        var failed = Assert.Single(audit.Events, e => e.Step == LineMoveStep.Switch && e.Kind == LineMoveAuditKind.Failed);
        Assert.Contains("IOException", failed.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", failed.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rollback_executor_that_throws_needs_a_manual_rollback()
    {
        var steps = new FakeSteps()
            .Fail(LineMoveStep.Verify, "Health red.")
            .Script(LineMoveStep.RolledBack, (_, _) => throw new InvalidOperationException("boom"));

        var outcome = await Runner(steps, new InMemoryAuditSink()).RunAsync(LineMoveTestData.Request(windowOpen: true), CancellationToken.None);

        Assert.Equal(LineMoveStatus.ManualRollbackRequired, outcome.Status);
    }

    [Fact]
    public void A_retry_backoff_the_delay_api_cannot_wait_for_is_refused()
    {
        var policy = new LineMoveRetryPolicy(3, TimeSpan.FromMinutes(1), 2.0, TimeSpan.FromDays(60));

        Assert.Throws<ArgumentOutOfRangeException>(() => policy.Validated());
    }
}
