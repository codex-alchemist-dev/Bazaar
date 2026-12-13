namespace Bazaar.Server.Council.AgentTools;

/// <summary>Names of the Council tools an agent can be granted.</summary>
public static class CouncilToolNames
{
    /// <summary>Casts the calling agent's ballot on an open vote.</summary>
    public const string CastBallot = "council.cast_ballot";

    /// <summary>Opens a vote on the calling agent's motion in the GC it is working in.</summary>
    public const string OpenVote = "council.open_vote";
}
