namespace Bazaar.RyuseiFuda.Revive;

/// <summary>
/// Operator configuration under <c>Bazaar:Revive</c> (docs/design/12, "Resume of stalled In progress cards" [PROPOSED]). Off until
/// <see cref="Enabled"/> is true, so a fresh install behaves as before.
/// </summary>
public sealed class ReviveOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:Revive";

    /// <summary>Whether the pass runs. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>Boards to serve. Empty serves every board.</summary>
    public List<Guid> ProjectIds { get; set; } = [];

    /// <summary>Most cards one pass reads from the boards, in one bounded query (the oldest first). A backlog past it is read on later passes as cards move.</summary>
    public int MaxCardsPerPass { get; set; } = 500;

    /// <summary>Time between passes.</summary>
    public TimeSpan PassInterval { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>How long a card must sit idle (no queued or running wake for its owner, no change) before it is re-woken.</summary>
    public TimeSpan IdleGap { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>The longest gap after repeated resumes that did not change the card. The gap doubles per unproductive resume.</summary>
    public TimeSpan MaxGap { get; set; } = TimeSpan.FromHours(8);

    /// <summary>Most resumes one card gets in any 24 hours.</summary>
    public int MaxResumesPerCardPerDay { get; set; } = 6;

    /// <summary>Most resumes one agent gets in any hour.</summary>
    public int MaxResumesPerAgentPerHour { get; set; } = 2;

    /// <summary>
    /// How long a card may stay unchanged, counted from the first resume at its current version, before the system hands it back to Ready
    /// with no owner (owner answer 2026-12-12, "Re-wake, then reassign"). Zero turns reassignment off.
    /// </summary>
    public TimeSpan ReassignAfter { get; set; } = TimeSpan.FromHours(24);

    /// <summary>Resumes that must have been written at the card's current version before it may be handed back.</summary>
    public int MinResumesBeforeReassign { get; set; } = 3;

    /// <summary>Most resumes one pass writes.</summary>
    public int MaxResumesPerPass { get; set; } = 3;

    /// <summary>
    /// Lowers <see cref="MaxResumesPerAgentPerHour"/> to the room the loop guard leaves after the Skimmer's scored wakes (doc 13), at least 1.
    /// It never raises the value. Returns true when it changed it.
    /// </summary>
    public bool ClampToGuard(int wakesPerHour, int scoredWakesPerHour)
    {
        var room = Math.Max(1, wakesPerHour - scoredWakesPerHour);
        if (MaxResumesPerAgentPerHour <= room)
        {
            return false;
        }

        MaxResumesPerAgentPerHour = room;
        return true;
    }

    /// <summary>The gap that applies after <paramref name="unproductive"/> resumes in a row left the card unchanged.</summary>
    public TimeSpan GapFor(int unproductive)
    {
        var gap = IdleGap;
        for (var i = 0; i < unproductive && gap < MaxGap; i++)
        {
            gap += gap;
        }

        return gap > MaxGap ? MaxGap : gap;
    }

    /// <summary>Throws when a value would disable a limit or make the pass spin.</summary>
    public void Validate()
    {
        Require(PassInterval >= TimeSpan.FromSeconds(1), nameof(PassInterval));
        Require(IdleGap > TimeSpan.Zero, nameof(IdleGap));
        Require(MaxCardsPerPass >= 1, nameof(MaxCardsPerPass));
        Require(MaxGap >= IdleGap, nameof(MaxGap));
        Require(MaxResumesPerCardPerDay >= 1, nameof(MaxResumesPerCardPerDay));
        Require(MaxResumesPerAgentPerHour >= 1, nameof(MaxResumesPerAgentPerHour));
        Require(ReassignAfter >= TimeSpan.Zero, nameof(ReassignAfter));
        Require(MinResumesBeforeReassign >= 1, nameof(MinResumesBeforeReassign));
        Require(MaxResumesPerPass >= 1, nameof(MaxResumesPerPass));
    }

    private static void Require(bool ok, string name)
    {
        if (!ok)
        {
            throw new InvalidOperationException($"{SectionName}:{name} is out of range.");
        }
    }
}
