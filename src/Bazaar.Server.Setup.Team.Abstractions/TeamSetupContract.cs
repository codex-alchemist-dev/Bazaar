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

    /// <summary>The roster slug that hires nobody. The shipped default.</summary>
    public const string NoneTemplate = "none";

    /// <summary>The shipped engineering roster slug.</summary>
    public const string CoreEngineeringTemplate = "core-engineering";
}
