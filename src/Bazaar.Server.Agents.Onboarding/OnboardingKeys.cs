using Bazaar.Server.Gc.Create;

namespace Bazaar.Server.Agents.Onboarding;

/// <summary>Names the onboarding item and the GC the introduction goes to.</summary>
public static class OnboardingKeys
{
    /// <summary>The inbox source ref of the agent's onboarding item.</summary>
    public static string SourceRef(Guid agentId) => "onboarding:" + agentId.ToString("D");

    /// <summary>
    /// The agent's home GC (doc 09, "Home GC and wrap-up turn"). The same seed the handover module uses, so both name one GC; a test
    /// holds the two equal.
    /// </summary>
    public static Guid HomeGcId(Guid agentId) => GcCreationRules.DeterministicGcId("agent-home:" + agentId.ToString("D"));

    /// <summary>The home GC title for the agent's name (same wording as the handover module).</summary>
    public static string HomeGcTitle(string agentName) => $"{agentName}: handover";
}
