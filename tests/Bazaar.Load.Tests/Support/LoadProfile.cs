namespace Bazaar.Load.Tests.Support;

/// <summary>
/// The intended load of one company and the 10x the hot paths must survive (docs/design/34, "Load, soak and chaos", PROPOSED).
/// The intended numbers come from limits the design docs already fix (wake loop of 20 agents per pass, 5 sockets per device,
/// 50 requests a second per connection, 20 mails a day per mailbox, jobs polled every 5 s in batches of 10); doc 49 leaves
/// the company size OPEN until the benchmark run, so the figures are a planning profile, not a product limit. Short runs scale
/// the 10x figures by <see cref="Scale"/> (default 1 = the full 10x for a few seconds); the long soak is opt-in.
/// </summary>
public static class LoadProfile
{
    /// <summary>The factor every hot path must survive over the intended load.</summary>
    public const int Factor = 10;

    /// <summary>Agents in one company (wake loop: 20 agents per pass).</summary>
    public const int Agents = 20;

    /// <summary>Humans in one company.</summary>
    public const int Humans = 3;

    /// <summary>Devices per person (wire allows 5 sockets per device).</summary>
    public const int DevicesPerHuman = 3;

    /// <summary>Wire connections: every agent session plus every human device.</summary>
    public const int IntendedConnections = Agents + (Humans * DevicesPerHuman);

    /// <summary>Intended company-wide GC messages a second at the busiest hour.</summary>
    public const int IntendedMessagesPerSecond = 5;

    /// <summary>Intended active GCs.</summary>
    public const int IntendedGcs = 30;

    /// <summary>Intended model calls in flight at once (wake loop: 4 turns at once, 20 agents per pass).</summary>
    public const int IntendedModelCallsInFlight = Agents;

    /// <summary>Intended mails sent in one burst (20 per mailbox per day, every agent mailing at once).</summary>
    public const int IntendedMailBurst = Agents;

    /// <summary>Intended background jobs per hour.</summary>
    public const int IntendedJobsPerHour = 120;

    /// <summary>Multiplier for the short run. <c>BAZAAR_LOAD_SCALE</c> (a decimal such as 0.2) shrinks it on a small machine.</summary>
    public static double Scale { get; } = ReadScale();

    /// <summary>True when the long soak is switched on (<c>BAZAAR_SOAK=1</c>, the nightly channel).</summary>
    public static bool SoakEnabled { get; } = Environment.GetEnvironmentVariable("BAZAAR_SOAK") is "1" or "true";

    /// <summary>Soak length in seconds (<c>BAZAAR_SOAK_SECONDS</c>, default 600).</summary>
    public static int SoakSeconds { get; } = int.TryParse(Environment.GetEnvironmentVariable("BAZAAR_SOAK_SECONDS"), out var s) && s > 0 ? s : 600;

    /// <summary>The 10x figure for <paramref name="intended"/>, scaled for the short run, never below 1.</summary>
    public static int Tenfold(int intended) => Math.Max(1, (int)Math.Round(intended * Factor * Scale));

    private static double ReadScale() =>
        double.TryParse(Environment.GetEnvironmentVariable("BAZAAR_LOAD_SCALE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 ? v : 1.0;

    /// <summary>Skips the calling test unless the long soak is on.</summary>
    public static void RequireSoak() =>
        Assert.SkipUnless(SoakEnabled, "Long soak is opt-in: set BAZAAR_SOAK=1 (nightly channel).");
}
