namespace Bazaar.Server.WorkLife;

/// <summary>What <see cref="IAgentHomeGcPoster"/> did.</summary>
public enum HomeGcPostOutcome
{
    /// <summary>The message is in the home GC (or was already, for the same client message id).</summary>
    Posted,

    /// <summary>The home GC cannot be made or is archived, or no poster is installed. A retry would not help.</summary>
    Nothing,

    /// <summary>The post failed in a way a retry may fix.</summary>
    Failed,
}

/// <summary>
/// Posts one visible, system-authored message into an agent's fixed home GC (docs/design/09, "Home GC and wrap-up turn"; docs/design/08 section
/// 7.1). It lets another module say something where people can read it, such as the memory maintenance report, without a side channel and without
/// knowing how the home GC is made. The text is posted as written: the caller composes it from facts and quotes any model text as data.
/// </summary>
public interface IAgentHomeGcPoster
{
    /// <summary>
    /// Posts <paramref name="text"/>. <paramref name="clientMessageId"/> keys the post, so a repeat returns the original and writes nothing new.
    /// </summary>
    Task<HomeGcPostOutcome> PostAsync(Guid agentId, string clientMessageId, string text, CancellationToken ct);
}
