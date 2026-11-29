using Bazaar.Server.Skimmer.Rules;
using Bazaar.Server.Skimmer.Scoring;

namespace Bazaar.Server.Skimmer.Shadow;

/// <summary>One GC message with the rules facts for the consumer's agent.</summary>
public sealed record ShadowMessage(GcMessageRef Message, GcMessageFacts Facts);

/// <summary>Reads GC messages in seq order. The GC log is the source of truth (doc 13, "Restart").</summary>
public interface IShadowMessageSource
{
    /// <summary>Up to <paramref name="limit"/> messages of the GC after <paramref name="afterSeq"/>, oldest first, with facts for this agent.</summary>
    Task<IReadOnlyList<ShadowMessage>> ReadAfterAsync(Guid gcId, ShadowAgentInfo agent, long afterSeq, int limit, CancellationToken ct);
}

/// <summary>The agent a consumer runs for.</summary>
/// <param name="AgentId">The agent.</param>
/// <param name="Profile">Its scoring profile.</param>
public sealed record ShadowAgentInfo(Guid AgentId, AgentProfile Profile);
