using Bazaar.Server.Kodo;

namespace Bazaar.Server.Rollout.Kodo;

/// <summary>
/// Rolls this server back through Kodo's slot-switch runbook (doc 46 section 22, the A/B slots; doc 49 section 6) when the halted build runs
/// here and this install is in a ring that auto-rolls back. It sends Kodo's own <c>rollback</c> control, so the Responder's owner approval and
/// device-signed step-up still gate it: nothing here waives them. A request that waits for the approval answers
/// <see cref="RolloutRollbackOutcome.Waiting"/> and is sent again with the same key, which the Responder treats as the same request.
/// Rolling back installs on other hosts needs a fleet transport that does not exist yet; this adapter never claims to have done it.
/// </summary>
public sealed class KodoSlotRollbackRequester(
    IKodoStatusSource status,
    IKodoControlHandler handler,
    IRingMembership membership,
    RolloutKodoOptions options,
    TimeProvider time) : IRolloutRollbackRequester
{
    /// <summary>The control id of the Kodo runbook.</summary>
    public const string Control = "rollback";

    /// <summary>The caller kind the Responder's audit shows.</summary>
    public const string CallerKind = "rollout";

    private static readonly Guid _callerId = new("7c1f2a54-3b0e-4f6d-9a58-0d4e6b1c8a21");

    // Lets a request whose approval expired start a fresh one, while a resend inside the window stays the same request.
    private static readonly TimeSpan _keyWindow = TimeSpan.FromHours(6);

    /// <inheritdoc />
    public async ValueTask<RolloutRollbackOutcome> RequestRollbackAsync(RolloutRollbackRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (options.InstallId is null || options.Version is null
            || !string.Equals(options.Version, request.Version, StringComparison.Ordinal)
            || !request.Rings.Contains(membership.RingFor(request.ReleaseId, options.InstallId), StringComparer.Ordinal))
        {
            // The halted build does not run here, or this install is not in a rolled-back ring: nothing local to switch.
            return RolloutRollbackOutcome.Declined;
        }

        if (status.Latest?.Status.Controls.FirstOrDefault(c => string.Equals(c.Control, Control, StringComparison.Ordinal)) is not { Enabled: true })
        {
            return RolloutRollbackOutcome.Waiting;
        }

        KodoControlOutcome outcome = await handler.HandleAsync(
            new KodoControlRequest(Control, KeyFor(request.ReleaseId, time.GetUtcNow()), new KodoCaller(_callerId, CallerKind)),
            cancellationToken).ConfigureAwait(false);
        return Map(outcome);
    }

    internal static RolloutRollbackOutcome Map(KodoControlOutcome outcome) => outcome switch
    {
        { Accepted: true, Code: "approval_pending" } => RolloutRollbackOutcome.Waiting,
        { Accepted: true } => RolloutRollbackOutcome.Accepted,
        { Code: "approval_denied" } => RolloutRollbackOutcome.Declined,
        _ => RolloutRollbackOutcome.Waiting,
    };

    internal static string KeyFor(string releaseId, DateTimeOffset now)
    {
        string id = string.Concat(releaseId.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-'));
        if (id.Length > 80)
        {
            id = id[..80];
        }

        return $"rollout-{id}-{now.ToUnixTimeSeconds() / (long)_keyWindow.TotalSeconds}";
    }
}
