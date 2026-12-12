namespace Bazaar.Server.Setup.Roadmap;

/// <summary>
/// The names other modules may rely on for the first-objective setup step (doc 45 section 1.15c, PROPOSED). Values only.
/// </summary>
public static class RoadmapSetupContract
{
    /// <summary>The setup step id.</summary>
    public const string StepId = "roadmap.first_objective";

    /// <summary>Plan setting: the title of the first objective. Empty means none is written.</summary>
    public const string TitleName = "roadmap.first_objective";

    /// <summary>Plan setting: one paragraph for the body of the objective document.</summary>
    public const string SummaryName = "roadmap.first_objective_summary";

    /// <summary>The phase slug the objective is filed under.</summary>
    public const string PhaseSlug = "launch";

    /// <summary>The Vault folder of objective documents (doc 38).</summary>
    public const string ObjectivesFolder = "roadmap/objectives/";

    /// <summary>The Vault folder of phase documents (doc 38).</summary>
    public const string PhasesFolder = "roadmap/phases/";
}
