namespace Bazaar.Server.Walkthrough;

/// <summary>What the first-run seed made, and whether a person has posted in its chat (doc 45 sections 1.15 and 2.9).</summary>
/// <param name="FirstAgentId">The seeded default agent, or null when none was seeded.</param>
/// <param name="FirstAgentName">That agent's display name, or null.</param>
/// <param name="FirstChatId">The seeded general group chat, or null.</param>
public sealed record FirstRunSeedState(Guid? FirstAgentId, string? FirstAgentName, Guid? FirstChatId);

/// <summary>Reads the first-run seed markers and the first chat's authorship. Read-only.</summary>
public interface IFirstRunSeedReader
{
    /// <summary>The seeded agent and chat; both null before setup seeded them.</summary>
    Task<FirstRunSeedState> ReadSeedAsync(CancellationToken cancellationToken = default);

    /// <summary>True when <paramref name="personId"/> has authored a message in <paramref name="chatId"/>.</summary>
    Task<bool> HasPostedAsync(Guid chatId, Guid personId, CancellationToken cancellationToken = default);
}
