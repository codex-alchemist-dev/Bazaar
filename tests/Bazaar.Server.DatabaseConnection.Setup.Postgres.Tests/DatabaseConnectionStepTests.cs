using Bazaar.Server.DatabaseConnection.Setup;
using Cdax.Setup;

namespace Bazaar.Server.DatabaseConnection.Setup.Tests;

public sealed class DatabaseConnectionStepTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SetupApplyContext _context = new(
        "hash", SetupEntryPath.File, "operator", null, null, new SetupStateSnapshot(new Dictionary<string, string>()), []);

    private sealed class RefusingSource : IHostConnectionSource
    {
        public ValueTask<HostConnectionLease> AcquireAsync(CancellationToken cancellationToken)
            => ValueTask.FromException<HostConnectionLease>(new InvalidOperationException("no cluster"));
    }

    private sealed class UnreachableSource : IHostConnectionSource
    {
        public ValueTask<HostConnectionLease> AcquireAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult(new HostConnectionLease("Host=127.0.0.1;Port=1;Username=x;Timeout=1;Pooling=false"));
    }

    [Fact]
    public void The_step_covers_the_database_section_and_runs_after_storage()
    {
        var step = new DatabaseConnectionStep(new RefusingSource());

        Assert.Equal("database.connection", step.Id);
        Assert.Equal(["database"], step.Covers);
        Assert.Equal(25, step.Order);
        Assert.True(SetupPlanSections.IsKnown("database"));
    }

    [Fact]
    public async Task A_source_that_cannot_acquire_fails_the_step_without_throwing()
    {
        var result = await new DatabaseConnectionStep(new RefusingSource()).ApplyAsync(new SetupPlan(), _context, Ct);

        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task An_unreachable_database_fails_the_step_and_the_message_hides_the_connection_string()
    {
        var result = await new DatabaseConnectionStep(new UnreachableSource()).ApplyAsync(new SetupPlan(), _context, Ct);

        Assert.False(result.Succeeded);
        Assert.DoesNotContain("127.0.0.1", result.Message ?? string.Empty, StringComparison.Ordinal);
    }
}
