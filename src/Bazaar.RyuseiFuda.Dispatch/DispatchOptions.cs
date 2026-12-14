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

    /// <summary>Most cards one pass reads from the boards, in one bounded query (the oldest first). A backlog past it is read on later passes as cards move.</summary>
    public int MaxCardsPerPass { get; set; } = 500;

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

    /// <summary>Random extra on each backoff, as a fraction of it (0.1 is up to 10 percent longer), so held cards and agents do not all come due on one pass.</summary>
    public double BackoffJitter { get; set; } = 0.1;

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
        Require(MaxCardsPerPass >= 1, nameof(MaxCardsPerPass));
        Require(MaxOpenOffers >= 1, nameof(MaxOpenOffers));
        Require(MaxOffersPerAgentPerHour >= 1, nameof(MaxOffersPerAgentPerHour));
        Require(OfferTimeout > TimeSpan.Zero, nameof(OfferTimeout));
        Require(BackoffBase > TimeSpan.Zero, nameof(BackoffBase));
        Require(BackoffMax >= BackoffBase, nameof(BackoffMax));
        Require(BackoffJitter is >= 0 and <= 1, nameof(BackoffJitter));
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
