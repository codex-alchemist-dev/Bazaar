using System.Collections.Frozen;

namespace Bazaar.Server.Agents.Inbox;

/// <summary>The inbox item kinds that can wake an agent (doc 06, "Wake model").</summary>
public static class InboxKind
{
    /// <summary>Pushed at the next tool boundary (doc 24 stack).</summary>
    public const string Interrupt = "interrupt";

    /// <summary>A mention or a direct message (doc 01).</summary>
    public const string Mention = "mention";

    /// <summary>A card is assigned to the agent, or review is requested (doc 12).</summary>
    public const string Assignment = "assignment";

    /// <summary>A Council ballot is requested (doc 10).</summary>
    public const string VoteRequest = "vote_request";

    /// <summary>A shift start or a reminder (doc 09).</summary>
    public const string Scheduled = "scheduled";

    /// <summary>Lucky mode start (doc 26).</summary>
    public const string Brainstorm = "brainstorm";

    /// <summary>A digest item the Skimmer moved to wake-now (doc 13).</summary>
    public const string SkimmerPromoted = "skimmer_promoted";

    /// <summary>Batched unmentioned GC activity (doc 06, digest).</summary>
    public const string GcDigest = "gc_digest";

    /// <summary>A Constitution change (doc 24, Propagation). Digest-class: it never wakes an agent.</summary>
    public const string Constitution = "constitution";

    /// <summary>An accepted reader hand-over is ready for the actor (doc 15, "Hand-over rows and delivery"). The source ref names the hand-over.</summary>
    public const string Handover = "handover";

    /// <summary>A RyuseiFuda one-shot timer fired (doc 38, Wake reasons). Keyed by the fire id; ranked with scheduled wakes.</summary>
    public const string RyuseiTimer = "ryusei_timer";

    /// <summary>A RyuseiFuda interval fired (doc 38, Wake reasons). Keyed by the fire id; ranked with scheduled wakes.</summary>
    public const string RyuseiInterval = "ryusei_interval";

    /// <summary>A RyuseiFuda watcher's predicate held (doc 38, Wake reasons). Keyed by the fire id; ranked with scheduled wakes.</summary>
    public const string RyuseiWatcher = "ryusei_watcher";

    /// <summary>A RyuseiFuda event trigger matched (doc 38, Wake reasons). Keyed by the fire id; ranked with scheduled wakes.</summary>
    public const string RyuseiEvent = "ryusei_event";

    /// <summary>A RyuseiFuda attach ping (doc 38, Ping, attach and new-GC). Keyed by the GC line's (gc_id, gc_seq); ranked with scheduled wakes.</summary>
    public const string RyuseiPing = "ryusei_ping";

    /// <summary>A red alert was repeated unacknowledged and calls the agent in, even off shift (doc 09, "Red-alert call-in"). The source ref is <c>alert:&lt;id&gt;</c>.</summary>
    public const string AlertCallIn = "alert_callin";

    /// <summary>A shift is ending and the agent has open cards: push work in progress and move its own cards before it rests (doc 09, "Home GC and wrap-up turn"). The source ref is <c>wrapup:&lt;episode&gt;</c>.</summary>
    public const string WrapUp = "wrap_up";

    /// <summary>A hired agent's first wake: introduce itself in its home GC before it takes work (doc 06, "Onboarding of hired agents"). The source ref is <c>onboarding:&lt;agent&gt;</c>. It is the only item an Onboarding agent wakes for, and the wake offers no tools.</summary>
    public const string Onboarding = "onboarding";

    /// <summary>Every known kind.</summary>
    public static IReadOnlySet<string> All { get; } = new[]
    {
        Interrupt, Mention, Assignment, VoteRequest, Scheduled, Brainstorm, SkimmerPromoted, GcDigest, Constitution, Handover,
        RyuseiTimer, RyuseiInterval, RyuseiWatcher, RyuseiEvent, RyuseiPing, AlertCallIn, WrapUp, Onboarding,
    }.ToFrozenSet(StringComparer.Ordinal);
}
