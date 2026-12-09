namespace Bazaar.RyuseiFuda.Intake;

/// <summary>How strictly an agent's new card must tie to the roadmap (docs/design/12, "Agent task creation (intake)" [PROPOSED]).</summary>
public enum IntakeMode
{
    /// <summary>The tool refuses every call.</summary>
    Off,

    /// <summary>Every card must name a roadmap objective whose status is planned or active. The default.</summary>
    Objective,

    /// <summary>The objective is optional; when given, it is still checked.</summary>
    Free,
}

/// <summary>Operator configuration under <c>Bazaar:Intake</c>. The tool and the proposer are offered only when <see cref="ProjectId"/> is set.</summary>
public sealed class IntakeOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:Intake";

    /// <summary>The longest card title the tool accepts.</summary>
    public const int TitleMaxLength = 200;

    /// <summary>Whether and how strictly the tool works. Default <see cref="IntakeMode.Objective"/>.</summary>
    public IntakeMode Mode { get; set; } = IntakeMode.Objective;

    /// <summary>The board the cards go to. Unset: no tool is offered.</summary>
    public Guid? ProjectId { get; set; }

    /// <summary>The Vault whose roadmap objectives the tool checks and the proposer lists. Unset: objectives cannot be checked, so <see cref="IntakeMode.Objective"/> refuses.</summary>
    public Guid? VaultId { get; set; }

    /// <summary>Calls per agent per hour (also the tool's policy quota).</summary>
    public int MaxPerAgentPerHour { get; set; } = 10;

    /// <summary>Most open agent-created cards one objective may hold.</summary>
    public int MaxOpenPerObjective { get; set; } = 20;

    /// <summary>Most open agent-created cards one board may hold.</summary>
    public int MaxOpenAgentCardsPerProject { get; set; } = 50;

    /// <summary>Move a new card to Ready (as the system) when its objective is active. Default true.</summary>
    public bool AutoReady { get; set; } = true;

    /// <summary>How many unstarted objectives the proposer lists in one turn.</summary>
    public int ProposerMaxObjectives { get; set; } = 5;
}
