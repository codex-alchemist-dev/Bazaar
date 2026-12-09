using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Gateway;

/// <summary>
/// The gateway tests' controllable clock. Cdax.Testing.FakeClock moves only <see cref="TimeProvider.GetUtcNow"/>, but the Kodo circuit breaker
/// (and so <c>HealthTracker</c>) measures its open duration with <see cref="TimeProvider.GetTimestamp"/>, which that clock leaves on the real
/// monotonic timer, so a breaker never leaves Open however far a test advances. This one moves both. It sits in an enclosing namespace of the
/// gateway tests, so it is the <c>FakeClock</c> they resolve even where <c>using Cdax.Testing;</c> is also present.
/// </summary>
internal sealed class FakeClock : FakeTimeProvider
{
    /// <summary>The start instant when none is given; the same value as <c>Cdax.Testing.FakeClock.DefaultStart</c>.</summary>
    public static readonly DateTimeOffset DefaultStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Creates a clock at <see cref="DefaultStart"/>.</summary>
    public FakeClock()
        : base(DefaultStart)
    {
    }

    /// <summary>Creates a clock at <paramref name="start"/>.</summary>
    public FakeClock(DateTimeOffset start)
        : base(start)
    {
    }
}
