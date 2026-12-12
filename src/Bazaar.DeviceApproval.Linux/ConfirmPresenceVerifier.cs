namespace Bazaar.DeviceApproval.Linux;

/// <summary>What the person chose in the confirm step.</summary>
public enum ConfirmChoice
{
    /// <summary>The person pressed Approve.</summary>
    Approved,

    /// <summary>The person pressed Cancel, pressed Escape or closed the dialog.</summary>
    Cancelled,

    /// <summary>No confirm surface exists (headless, no window).</summary>
    Unavailable,
}

/// <summary>The head's confirm surface: shows the action text and asks the person to approve or cancel. The head implements it with a modal.</summary>
public interface IApprovalConfirmation
{
    /// <summary>Asks afresh. <paramref name="reason"/> names the action and the first hex characters of its hash.</summary>
    ValueTask<ConfirmChoice> ConfirmAsync(string reason, CancellationToken cancellationToken);
}

/// <summary>
/// The Linux presence check (doc 32 section 5a.2): an explicit confirm step, because Linux has no Hello. It asks afresh on every call,
/// remembers nothing, and treats a timeout as cancelled. It proves the person looked at the action, not who they are.
/// </summary>
public sealed class ConfirmPresenceVerifier(IApprovalConfirmation confirmation, TimeSpan? timeout = null) : IPresenceVerifier
{
    /// <summary>The shipped time the person has to answer.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    private readonly TimeSpan _timeout = timeout ?? DefaultTimeout;

    /// <inheritdoc />
    public async ValueTask<PresenceOutcome> VerifyAsync(string reason, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeout);
        try
        {
            var choice = await confirmation.ConfirmAsync(reason, limit.Token).ConfigureAwait(false);
            return choice switch
            {
                ConfirmChoice.Approved => PresenceOutcome.Verified,
                ConfirmChoice.Unavailable => PresenceOutcome.Unavailable,
                _ => PresenceOutcome.Cancelled,
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return PresenceOutcome.Cancelled;
        }
    }
}
