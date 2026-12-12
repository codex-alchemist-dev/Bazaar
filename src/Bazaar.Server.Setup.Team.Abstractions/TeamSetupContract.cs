namespace Bazaar.Server.Setup.Team;

/// <summary>
/// The names other modules and tools may rely on for the team roster setup step (doc 45 section 1.15a, PROPOSED). Values only.
/// </summary>
public static class TeamSetupContract
{
    /// <summary>The setup step id.</summary>
    public const string StepId = "team.roster";

    /// <summary>Plan setting: the roster template slug.</summary>
    public const string TemplateName = "team.template";

    /// <summary>Plan setting: wire agent task creation (the intake project and Vault, and the tool for the planning role).</summary>
    public const string IntakeName = "team.intake";

    /// <summary>Plan setting: give every role its part of the <c>work-loop</c> tool bundle (the owner approves it once with a device signature) and write <c>Bazaar:Ryusei:ProjectId</c>.</summary>
    public const string WorkLoopName = "team.work_loop";

    /// <summary>The tool the planning role of a roster asks for when intake is wired; held only after the owner's signed approval.</summary>
    public const string CreateTaskTool = "kanban.create_task";

    /// <summary>The project slug the step makes or finds for intake.</summary>
    public const string IntakeProjectSlug = "company";

    /// <summary>The configuration key of the Vault the step reuses for intake.</summary>
    public const string VaultIdConfigKey = "Memory:Vault:VaultId";

    /// <summary>The roster slug that hires nobody. The shipped default.</summary>
    public const string NoneTemplate = "none";

    /// <summary>The shipped engineering roster slug.</summary>
    public const string CoreEngineeringTemplate = "core-engineering";
}
