using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Policy;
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

    private sealed class FakeProbe(params string[] denied) : IToolPolicyEngine
    {
        public PolicyDecision Evaluate(DispatchContext context) => throw new InvalidOperationException("the snapshot must not evaluate");

        public PolicyDecision Probe(DispatchContext context) =>
            denied.Contains(context.Tool)
                ? new PolicyDecision(PolicyOutcome.Deny, PolicyReason.TierDenied)
                : new PolicyDecision(PolicyOutcome.Allow, PolicyReason.Autonomous);
    }

    private sealed class FakeGrants(params GrantedApproval[] rows) : IGrantedApprovalReader
    {
        public ValueTask<IReadOnlyList<GrantedApproval>> ListGrantedAsync(string agentId, DateTimeOffset now, CancellationToken ct = default) =>
            ValueTask.FromResult<IReadOnlyList<GrantedApproval>>(rows);
    }

    [Fact]
    public async Task The_snapshot_lists_the_tools_the_probe_refuses_and_the_live_approvals()
    {
        var registry = CapabilityRegistry.Create([
            new ToolCapability("mail.send", ToolTier.OwnerApproves, CapabilityClass.Read, SessionRoles.Actor),
            new ToolCapability("fs.read", ToolTier.Autonomous, CapabilityClass.Read, SessionRoles.Actor),
        ]);
        var expiry = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
        var provider = new PermissionSnapshotProvider(
            new FakeTaintReader(TaintState.Soft),
            registry,
            new FakeProbe("fs.read"),
            new FakeGrants(new GrantedApproval("mail.send", expiry)),
            TimeProvider.System);

        var snapshot = await provider.ReadAsync(Guid.CreateVersion7(), Ct);

        Assert.NotNull(snapshot);
        Assert.Equal(["fs.read"], snapshot.Withheld);
        Assert.Equal("mail.send", Assert.Single(snapshot.Granted).Tool);
    }

    [Fact]
    public async Task Without_a_registry_or_grant_reader_those_parts_are_empty_but_the_taint_still_shows()
    {
        var snapshot = await new PermissionSnapshotProvider(new FakeTaintReader(TaintState.Hard)).ReadAsync(Guid.CreateVersion7(), Ct);

        Assert.NotNull(snapshot);
        Assert.Equal(TaintState.Hard, snapshot.Taint);
        Assert.Empty(snapshot.Withheld);
        Assert.Empty(snapshot.Granted);
    }

    private sealed class ThrowingTaintReader : IAgentSessionTaintReader
    {
        public ValueTask<TaintState> GetActiveTaintAsync(string agentId, CancellationToken ct = default) =>
            throw new InvalidOperationException("directory unavailable");
    }
}
