namespace Bazaar.RyuseiFuda.Dispatch;

/// <summary>
/// Operator configuration under <c>Bazaar:Dispatch</c> (docs/design/12, "Dispatch of unassigned Ready cards" [PROPOSED]). Off until
/// <see cref="Enabled"/> is true, so a fresh install behaves as before.
/// </summary>
public sealed class DispatchOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:Dispatch";

    /// <summary>Whether the pass runs. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>Boards to serve. Empty serves every board.</summary>
    public List<Guid> ProjectIds { get; set; } = [];

    /// <summary>When non-empty, only agents whose free-text role equals one of these (case-insensitive) are offered work.</summary>
    public List<string> EligibleRoles { get; set; } = [];

    /// <summary>Time between passes.</summary>
    public TimeSpan PassInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Most offers one pass makes.</summary>
    public int MaxOffersPerPass { get; set; } = 1;

    /// <summary>Most offered-but-unclaimed cards at once.</summary>
    public int MaxOpenOffers { get; set; } = 3;

    /// <summary>Most offers one agent receives per hour.</summary>
    public int MaxOffersPerAgentPerHour { get; set; } = 4;

    /// <summary>How long an offer may sit unclaimed before it is withdrawn.</summary>
    public TimeSpan OfferTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Hold on a (card, agent) pair, and on an agent, after one miss. Doubles per miss in a row.</summary>
    public TimeSpan BackoffBase { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>The longest backoff.</summary>
    public TimeSpan BackoffMax { get; set; } = TimeSpan.FromHours(2);

    /// <summary>Misses in a row after which the agent itself is held for any card.</summary>
    public int MaxMissesInARow { get; set; } = 3;

    /// <summary>
    /// Lowers <see cref="MaxOffersPerAgentPerHour"/> to the room the loop guard leaves after the Skimmer's scored wakes (doc 13): the guard's
    /// total minus the scored cap, at least 1. It never raises the value. Returns true when it changed it.
    /// </summary>
    public bool ClampToGuard(int wakesPerHour, int scoredWakesPerHour)
    {
        var room = Math.Max(1, wakesPerHour - scoredWakesPerHour);
        if (MaxOffersPerAgentPerHour <= room)
        {
            return false;
        }

        MaxOffersPerAgentPerHour = room;
        return true;
    }

    /// <summary>Throws when a value would disable a limit or make the pass spin.</summary>
    public void Validate()
    {
        Require(PassInterval >= TimeSpan.FromSeconds(1), nameof(PassInterval));
        Require(MaxOffersPerPass >= 1, nameof(MaxOffersPerPass));
        Require(MaxOpenOffers >= 1, nameof(MaxOpenOffers));
        Require(MaxOffersPerAgentPerHour >= 1, nameof(MaxOffersPerAgentPerHour));
        Require(OfferTimeout > TimeSpan.Zero, nameof(OfferTimeout));
        Require(BackoffBase > TimeSpan.Zero, nameof(BackoffBase));
        Require(BackoffMax >= BackoffBase, nameof(BackoffMax));
        Require(MaxMissesInARow >= 1, nameof(MaxMissesInARow));
    }

    private static void Require(bool ok, string name)
    {
        if (!ok)
        {
            throw new InvalidOperationException($"{SectionName}:{name} is out of range.");
        }
    }
}
