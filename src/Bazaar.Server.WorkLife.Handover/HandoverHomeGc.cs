using Bazaar.Server.Gc.Create;

namespace Bazaar.Server.WorkLife.Handover;

/// <summary>The one fixed home GC of an agent, where its handover note and daily plan go (docs/design/09, "Home GC and wrap-up turn").</summary>
public static class HandoverHomeGc
{
    /// <summary>The GC id for the agent. Deterministic, so a restart or a second host names the same GC.</summary>
    public static Guid IdFor(Guid agentId) => GcCreationRules.DeterministicGcId("agent-home:" + agentId.ToString("D"));

    /// <summary>The GC title for the agent's name.</summary>
    public static string TitleFor(string agentName) => $"{agentName}: handover";
}
