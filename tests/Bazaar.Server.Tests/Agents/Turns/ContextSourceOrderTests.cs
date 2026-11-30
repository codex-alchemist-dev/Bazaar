using Bazaar.Server.Tests.Agents.Turns.Context;
using System.Reflection;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Wire.Sync;
using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;

namespace Bazaar.Server.Tests.Agents.Turns;

/// <summary>
/// The soul charter must precede the GC backread in the assembled context, whatever order the components registered in.
/// <see cref="ContextSourceOrder"/> makes that explicit, and <see cref="TurnContextAssembler"/> sorts its sources by it.
/// </summary>
public class ContextSourceOrderTests
{
    [Fact]
    public void The_charter_comes_before_the_gc_backread()
    {
        Assert.True(ContextSourceOrder.Charter < ContextSourceOrder.GcBackread);
    }

    [Fact]
    public void The_soul_charter_source_and_the_gc_backread_source_carry_their_order()
    {
        var soul = new SoulContextSource(new EmptyCharterSource());
        var gc = new GcContextSource(new UnusedGcStreamSource(), new UnusedGcReadAccess(), new GcContextOptions());

        Assert.Equal(ContextSourceOrder.Charter, soul.Order);
        Assert.Equal(ContextSourceOrder.GcBackread, gc.Order);
    }

    /// <summary>Registering the GC source first must still assemble it second.</summary>
    [Fact]
    public void The_assembler_sorts_sources_by_order_whatever_the_registration_order()
    {
        var gc = new GcContextSource(new UnusedGcStreamSource(), new UnusedGcReadAccess(), new GcContextOptions());
        var soul = new SoulContextSource(new EmptyCharterSource());

        var assembler = new TurnContextAssembler([gc, soul], ContextBudget.Defaults);
        var sources = (IReadOnlyList<IContextSource>)typeof(TurnContextAssembler)
            .GetField("_sources", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(assembler)!;

        Assert.IsType<SoulContextSource>(sources[0]);
        Assert.IsType<GcContextSource>(sources[1]);
    }

    /// <summary>Stands in for the GC stream. The order tests never read from it.</summary>
    private sealed class UnusedGcStreamSource : IGcStreamSource
    {
        public ValueTask<GcHead?> GetHeadAsync(Guid gcId, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<IReadOnlyList<WireGcMessage>> ReadAsync(Guid gcId, long after, long editAfter, long afterEv, int limit, CancellationToken ct) =>
            throw new NotSupportedException();

        public ValueTask<IReadOnlyList<WireGcMessage>> ReadTailAsync(Guid gcId, int limit, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<int> CountUnreadAsync(Guid gcId, Guid viewerId, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>Stands in for read access. The order tests never ask for a grant.</summary>
    private sealed class UnusedGcReadAccess : IGcReadAccess
    {
        public ValueTask<GcReadGrant> GetGrantAsync(Guid gcId, GcPrincipal viewer, CancellationToken ct) => throw new NotSupportedException();
    }
}
