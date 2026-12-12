namespace Bazaar.Server.Agents.Inbox;

/// <summary>The wake priority order from doc 06 ("Wake model"). A lower rank is a higher priority.</summary>
public static class InboxPriority
{
    /// <summary>The rank of an inbox kind; lower is higher priority.</summary>
    /// <exception cref="ArgumentException">The kind is not a known <see cref="InboxKind"/>.</exception>
    public static int Rank(string kind) => kind switch
    {
        InboxKind.Interrupt => 0,
        // A red-alert call-in and a shift wrap-up outrank ordinary work; they rank with a mention (PROPOSED order, doc 09).
        InboxKind.Mention or InboxKind.AlertCallIn or InboxKind.WrapUp or InboxKind.Onboarding => 1,
        InboxKind.Assignment => 2,
        InboxKind.VoteRequest => 3,
        // RyuseiFuda wakes are scheduled wakes (doc 38 says the normal wake priority applies); the doc 06 order is PROPOSED.
        InboxKind.Scheduled or InboxKind.RyuseiTimer or InboxKind.RyuseiInterval or InboxKind.RyuseiWatcher or InboxKind.RyuseiEvent or InboxKind.RyuseiPing => 4,
        // A hand-over answers work the agent asked a reader for, so it ranks with the scheduled wakes (PROPOSED order).
        InboxKind.Handover => 4,
        InboxKind.Brainstorm => 5,
        InboxKind.SkimmerPromoted => 6,
        InboxKind.GcDigest => 7,
        InboxKind.Constitution => 8,
        _ => throw new ArgumentException($"Unknown inbox kind '{kind}'.", nameof(kind)),
    };

    /// <summary>True when <paramref name="kind"/> is a known <see cref="InboxKind"/>.</summary>
    public static bool IsKnown(string kind) => kind is not null && InboxKind.All.Contains(kind);
}
