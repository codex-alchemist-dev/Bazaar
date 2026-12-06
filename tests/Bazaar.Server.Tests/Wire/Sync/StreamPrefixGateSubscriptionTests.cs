using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Wire.Sync;

namespace Bazaar.Server.Tests.Wire.Sync;

/// <summary>Streams whose name carries an id, such as <c>pane:&lt;id&gt;</c>, are open only through the one <see cref="IStreamPrefixGate"/> that owns the prefix.</summary>
public class StreamPrefixGateSubscriptionTests
{
    private sealed class OwnerOnlyGate(string prefix) : IStreamPrefixGate
    {
        public string Prefix => prefix;

        public ValueTask<bool> CanSubscribeAsync(Guid principalId, PrincipalKind principalKind, string stream, CancellationToken ct) =>
            ValueTask.FromResult(principalKind == PrincipalKind.Owner && stream.Length > prefix.Length);
    }

    private sealed class ExactGate(string stream) : IStreamGate
    {
        public string Stream => stream;

        public ValueTask<bool> CanSubscribeAsync(Guid principalId, PrincipalKind principalKind, CancellationToken ct) => ValueTask.FromResult(false);
    }

    private static SubscriptionEngine EngineWith(SyncHarness h, IStreamPrefixGate[] prefixGates, IStreamGate[]? gates = null) =>
        new(h.Log, h.Log, h.Dispatcher, h.Options, null, null, gates, prefixGates);

    private static async Task<string> SubscribeAsync(SyncHarness.Connection c, string stream)
    {
        var outcome = await c.Session.SubscribeAsync(new Subscribe([new StreamCursor(stream, 0, 0)]), CancellationToken.None);
        await outcome.StartAsync();
        await c.SettleAsync();
        return Assert.Single(outcome.Result.Results).Status;
    }

    [Fact]
    public async Task Without_a_gate_a_pane_stream_is_denied()
    {
        using var h = new SyncHarness();
        using var c = new SyncHarness.Connection(h.Engine, SyncHarness.Alice, 50, paused: false, PrincipalKind.Owner);

        Assert.Equal(SubscribeStatuses.Denied, await SubscribeAsync(c, "pane:t1"));
        Assert.Empty(c.Session.Streams);
    }

    [Fact]
    public async Task The_owner_is_ok_and_the_stream_is_listed_and_unsubscribe_removes_it()
    {
        using var h = new SyncHarness();
        using var c = new SyncHarness.Connection(EngineWith(h, [new OwnerOnlyGate("pane:")]), SyncHarness.Alice, 50, paused: false, PrincipalKind.Owner);

        Assert.Equal(SubscribeStatuses.Ok, await SubscribeAsync(c, "pane:t1"));
        Assert.Equal(["pane:t1"], c.Session.Streams);

        c.Session.Unsubscribe(["pane:t1"]);
        Assert.Empty(c.Session.Streams);
    }

    [Theory]
    [InlineData(PrincipalKind.Agent)]
    [InlineData(PrincipalKind.Human)]
    public async Task Any_other_principal_is_denied_and_nothing_is_recorded(PrincipalKind kind)
    {
        using var h = new SyncHarness();
        using var c = new SyncHarness.Connection(EngineWith(h, [new OwnerOnlyGate("pane:")]), SyncHarness.Alice, 50, paused: false, kind);

        Assert.Equal(SubscribeStatuses.Denied, await SubscribeAsync(c, "pane:t1"));
        Assert.Empty(c.Session.Streams);
    }

    [Fact]
    public async Task A_gate_for_another_prefix_does_not_open_the_stream()
    {
        using var h = new SyncHarness();
        using var c = new SyncHarness.Connection(EngineWith(h, [new OwnerOnlyGate("other:")]), SyncHarness.Alice, 50, paused: false, PrincipalKind.Owner);

        Assert.Equal(SubscribeStatuses.Denied, await SubscribeAsync(c, "pane:t1"));
    }

    [Fact]
    public async Task An_exact_gate_wins_over_a_prefix_gate()
    {
        using var h = new SyncHarness();
        var engine = EngineWith(h, [new OwnerOnlyGate("pane:")], [new ExactGate("pane:t1")]);
        using var c = new SyncHarness.Connection(engine, SyncHarness.Alice, 50, paused: false, PrincipalKind.Owner);

        Assert.Equal(SubscribeStatuses.Denied, await SubscribeAsync(c, "pane:t1"));
    }

    [Fact]
    public void Two_gates_for_one_prefix_are_refused_when_the_engine_is_built()
    {
        using var h = new SyncHarness();

        Assert.Throws<InvalidOperationException>(() => EngineWith(h, [new OwnerOnlyGate("pane:"), new OwnerOnlyGate("pane:")]));
        Assert.Throws<InvalidOperationException>(() => EngineWith(h, [new OwnerOnlyGate("")]));
    }
}
