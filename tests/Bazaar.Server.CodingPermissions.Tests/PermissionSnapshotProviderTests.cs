using Bazaar.Server.CodingPermissions;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.CodingPermissions.Tests;

/// <summary>The permission snapshot provider reads the same session taint the dispatcher gate reads.</summary>
public sealed class PermissionSnapshotProviderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeTaintReader(TaintState level) : IAgentSessionTaintReader
    {
        public string? AskedFor { get; private set; }

        public ValueTask<TaintState> GetActiveTaintAsync(string agentId, CancellationToken ct = default)
        {
            AskedFor = agentId;
            return ValueTask.FromResult(level);
        }
    }

    [Fact]
    public async Task The_snapshot_carries_the_agents_active_taint()
    {
        var agent = Guid.CreateVersion7();
        var reader = new FakeTaintReader(TaintState.Hard);

        var snapshot = await new PermissionSnapshotProvider(reader).ReadAsync(agent, Ct);

        Assert.NotNull(snapshot);
        Assert.Equal(TaintState.Hard, snapshot.Taint);
        Assert.Equal(agent.ToString("D"), reader.AskedFor);
    }

    [Fact]
    public async Task Without_a_taint_reader_there_is_no_snapshot()
    {
        Assert.Null(await new PermissionSnapshotProvider(null).ReadAsync(Guid.CreateVersion7(), Ct));
    }

    [Fact]
    public async Task A_failing_taint_read_throws_so_the_turn_fails_closed()
    {
        var reader = new ThrowingTaintReader();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new PermissionSnapshotProvider(reader).ReadAsync(Guid.CreateVersion7(), Ct));
    }

    private sealed class ThrowingTaintReader : IAgentSessionTaintReader
    {
        public ValueTask<TaintState> GetActiveTaintAsync(string agentId, CancellationToken ct = default) =>
            throw new InvalidOperationException("directory unavailable");
    }
}
