using Cdax.Testing;

namespace Bazaar.WireProperties;

/// <summary>
/// Seeds for the real-Postgres property tests: a fixed regression list, a deterministic sweep, and the seed from
/// <see cref="TestSeed.EnvironmentVariable"/> when it is set. The sweep is small per PR; the nightly run raises it with
/// <c>BAZAAR_PROPERTY_SWEEP</c> (doc 34 L7: "small set per PR, large nightly").
/// </summary>
internal static class PropertySeeds
{
    public const string SweepVariable = "BAZAAR_PROPERTY_SWEEP";
    private const int _defaultSweep = 6;

    /// <summary>Seeds that caught bugs or cover edge shapes. Never remove one.</summary>
    private static ulong[] Regression => [1, 2, 3, 42];

    public static IEnumerable<TestSeed> All()
    {
        foreach (var value in Regression)
        {
            yield return new TestSeed(value);
        }

        var sweep = int.TryParse(Environment.GetEnvironmentVariable(SweepVariable), out var n) && n >= 0 ? n : _defaultSweep;
        var derive = new DeterministicIds(new TestSeed(0x6A09E667F3BCC908));
        for (var i = 0; i < sweep; i++)
        {
            yield return new TestSeed(derive.NextUInt64());
        }

        var pinned = Environment.GetEnvironmentVariable(TestSeed.EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(pinned))
        {
            yield return TestSeed.Resolve(pinned);
        }
    }
}
