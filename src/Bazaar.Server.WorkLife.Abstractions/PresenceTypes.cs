namespace Bazaar.Server.WorkLife;

/// <summary>
/// Availability input to presence (doc 23, "Activity and presence"). Mirrors the states of doc 09.
/// </summary>
public enum PresenceAvailability
{
    OnShift,
    Draining,
    Break,
    Off,
    Vacation,
}

/// <summary>The current activity of an agent's turn (doc 23, from doc 06).</summary>
public enum PresenceActivityKind
{
    Idle,
    ModelCall,
    Tool,

    /// <summary>Waiting on a reply, an approval, or a Kanban prerequisite.</summary>
    Waiting,
    Drafting,
}

/// <summary>Class of the tool in use. Only meaningful when the activity is <see cref="PresenceActivityKind.Tool"/>.</summary>
public enum PresenceToolClass
{
    None,
    Research,
    Review,
    EditOrBuild,
}

/// <summary>The kind of GC the current turn runs in.</summary>
public enum PresenceGcContext
{
    Other,
    CouncilOrVote,
    OtherProjectGc,
    ProjectGc,
}

/// <summary>Base presence labels (doc 23, DECISIONS-LOG C43). The idle label is supplied by the caller.</summary>
public enum PresenceLabel
{
    OnVacation,
    Sleeping,
    InMeeting,
    Researching,
    Reviewing,
    Thinking,
    Working,
    HelpingAnotherProject,
}

/// <summary>
/// Overlays shown beside the base label. <see cref="Ward"/> is set from <see cref="PresenceInput.InWard"/>, which the Psych Ward
/// state (doc 26) supplies.
/// </summary>
[Flags]
public enum PresenceOverlay
{
    None = 0,
    OnBreak = 1 << 0,
    WaitingForApproval = 1 << 1,
    Throttled = 1 << 2,
    Covered = 1 << 3,
    Ward = 1 << 4,
    Idle = 1 << 5,
}
