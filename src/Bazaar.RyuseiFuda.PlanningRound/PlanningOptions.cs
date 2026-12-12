namespace Bazaar.RyuseiFuda.PlanningRound;

/// <summary>
/// Operator configuration under <c>Bazaar:Planning</c> (docs/design/38, "Planning round" [PROPOSED]). Off until <see cref="Enabled"/> is true,
/// so a fresh install behaves as before.
/// </summary>
public sealed class PlanningOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:Planning";

    /// <summary>The fixed purpose text of the planning trigger. Also how the pass recognises its own trigger.</summary>
    public const string Purpose = "Planning round. The planner looks at the active objectives that have no open card, breaks each into small cards with kanban.create_task and says in this GC what it made. Everyone else here waits for a card.";

    /// <summary>Whether the pass runs. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>The free-text role of the planner (case-insensitive, exact). The oldest active agent with this role is the planner.</summary>
    public string PlannerRole { get; set; } = "Architect";

    /// <summary>
    /// Free-text roles (case-insensitive, exact) whose active agents join each planning GC next to the planner, so a card made there can be assigned or
    /// offered to them (doc 12: an assignee must be a member of the card's origin GC). Empty means the planner alone.
    /// </summary>
    public List<string> ParticipantRoles { get; set; } = [];

    /// <summary>Most participants besides the planner. The Ryusei ping fan-out cap still applies.</summary>
    public int MaxParticipants { get; set; } = 7;

    /// <summary>How often a planning round fires. The Ryusei interval floor still applies.</summary>
    public TimeSpan Every { get; set; } = TimeSpan.FromHours(4);

    /// <summary>Time between passes.</summary>
    public TimeSpan PassInterval { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Throws when a value would make the pass spin or the trigger meaningless.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(PlannerRole))
        {
            throw new InvalidOperationException($"{SectionName}:{nameof(PlannerRole)} is out of range.");
        }

        if (MaxParticipants < 0)
        {
            throw new InvalidOperationException($"{SectionName}:{nameof(MaxParticipants)} is out of range.");
        }

        if (Every < TimeSpan.FromMinutes(1))
        {
            throw new InvalidOperationException($"{SectionName}:{nameof(Every)} is out of range.");
        }

        if (PassInterval < TimeSpan.FromSeconds(1))
        {
            throw new InvalidOperationException($"{SectionName}:{nameof(PassInterval)} is out of range.");
        }
    }
}
