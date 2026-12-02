using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Model;

namespace Bazaar.Server.Gc.Mentions;

/// <summary>The broadcast settings in force: <c>gc.broadcast_mentions</c> and <c>gc.broadcast_mention_rate_per_hour</c>.</summary>
/// <param name="Policy">Who may use @here and @all.</param>
/// <param name="RatePerHour">How many broadcasts an agent may post per GC per hour.</param>
public sealed record BroadcastLimits(BroadcastPolicy Policy, int RatePerHour)
{
    /// <summary>The most protective answer: only the owner may broadcast. Used when a setting cannot be read.</summary>
    public static BroadcastLimits OwnerOnly { get; } = new(BroadcastPolicy.OwnerOnly, 0);
}

/// <summary>Reads the broadcast settings. An implementation that cannot answer returns <see cref="BroadcastLimits.OwnerOnly"/>.</summary>
public interface IBroadcastLimitSource
{
    /// <summary>The current limits.</summary>
    ValueTask<BroadcastLimits> GetAsync(CancellationToken ct);
}

/// <summary>Counts the broadcasts a sender made in one GC over the trailing hour (docs/design/01 "Mentions", rate per hour).</summary>
public interface IBroadcastRateCounter
{
    /// <summary>Broadcasts by <paramref name="senderId"/> in <paramref name="gcId"/> in the trailing hour.</summary>
    int CountInLastHour(Guid gcId, Guid senderId);

    /// <summary>Records one broadcast now.</summary>
    void Record(Guid gcId, Guid senderId);
}

/// <summary>What a broadcast check decided for one message.</summary>
/// <param name="Requested">The text holds an unquoted @here or @all.</param>
/// <param name="Targets">The principals the broadcast mentions: the GC's active members except the author. Empty when not allowed.</param>
/// <param name="Denial">Why the broadcast was not honoured, or <see cref="BroadcastDenial.None"/>.</param>
public sealed record BroadcastOutcome(bool Requested, IReadOnlyList<Guid> Targets, BroadcastDenial Denial)
{
    /// <summary>No broadcast in the text.</summary>
    public static BroadcastOutcome None { get; } = new(false, [], BroadcastDenial.None);

    /// <summary>True when a broadcast was requested and allowed, so <see cref="Targets"/> are mentioned.</summary>
    public bool Applies => Requested && Denial == BroadcastDenial.None;
}

/// <summary>
/// Decides what an @here or @all in a message does. A broadcast to everyone mentions every active member except the author, the
/// same as listing each one by hand, so the inbox rows are the ordinary mention rows (docs/design/01 "Mentions", doc 06). A
/// broadcast that is not allowed (a human co-member, owner-only policy, over the hourly rate, or a setting or counter that cannot
/// answer) is not refused: the message stays plain text and carries no broadcast mentions. [PROPOSED]: the rate window is in
/// memory per (GC, sender) and resets on restart.
/// </summary>
public sealed class BroadcastMentionService(IBroadcastLimitSource? limits, IBroadcastRateCounter? counter)
{
    /// <summary>Checks one message.</summary>
    /// <param name="gcId">The GC.</param>
    /// <param name="author">The sender, with its kind.</param>
    /// <param name="text">The message text.</param>
    /// <param name="activeMemberIds">The GC's active members now.</param>
    /// <param name="ct">Cancellation.</param>
    public async ValueTask<BroadcastOutcome> EvaluateAsync(
        Guid gcId, GcViewer author, string text, IEnumerable<Guid> activeMemberIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(author);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(activeMemberIds);

        if (MentionText.FindBroadcasts(text).Count == 0)
            return BroadcastOutcome.None;

        // Fail closed: a limit source that is missing or cannot answer leaves owner-only in force.
        var limit = BroadcastLimits.OwnerOnly;
        if (limits is not null)
        {
            try
            {
                limit = await limits.GetAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                limit = BroadcastLimits.OwnerOnly;
            }
        }

        var used = 0;
        if (author.Kind == PrincipalKind.Agent && limit.Policy != BroadcastPolicy.OwnerOnly)
        {
            try
            {
                if (counter is null)
                    return Denied(BroadcastDenial.AgentNotAllowedByPolicy);
                used = counter.CountInLastHour(gcId, author.PrincipalId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Denied(BroadcastDenial.AgentNotAllowedByPolicy);
            }
        }

        var check = BroadcastPolicyRules.CanBroadcast(author, limit.Policy, used, limit.RatePerHour);
        if (!check.Allowed)
            return Denied(check.Denial);

        var targets = activeMemberIds.Where(id => id != author.PrincipalId).Distinct().ToList();
        return new BroadcastOutcome(true, targets, BroadcastDenial.None);
    }

    /// <summary>Counts a broadcast that was written. Only agents are counted; a failing counter is ignored.</summary>
    public void RecordUsed(Guid gcId, GcViewer author, BroadcastOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(author);
        ArgumentNullException.ThrowIfNull(outcome);
        if (!outcome.Applies || author.Kind != PrincipalKind.Agent || counter is null)
            return;
        try
        {
            counter.Record(gcId, author.PrincipalId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The post is already written; a lost count only loosens the window.
        }
    }

    private static BroadcastOutcome Denied(BroadcastDenial denial) => new(true, [], denial);
}
