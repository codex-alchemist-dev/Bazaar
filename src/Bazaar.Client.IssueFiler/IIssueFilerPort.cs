namespace Bazaar.Client.IssueFiler;

/// <summary>
/// The client's seam to the Issue Filer hold routes (docs/design/70 section 12, Holds view). A head supplies an implementation through
/// <c>PaneModuleContext.With</c>; without one the pane says it is not connected and decides nothing. Implementations never throw for a
/// server problem. The decider is the authenticated viewer; the client never names one. The owner signature on approval (doc 32) is not
/// part of this stage, so the port has no signature parameter.
/// </summary>
public interface IIssueFilerPort
{
    /// <summary>The holds that still wait for a decision, with the exact stored redacted draft. Listing approves nothing.</summary>
    ValueTask<IssueFilerResult> ListHoldsAsync(CancellationToken cancellationToken);

    /// <summary>Approves one hold, which files its stored redacted draft.</summary>
    ValueTask<IssueFilerResult> ApproveAsync(Guid holdId, CancellationToken cancellationToken);

    /// <summary>Rejects one hold. Nothing is sent.</summary>
    ValueTask<IssueFilerResult> RejectAsync(Guid holdId, CancellationToken cancellationToken);
}
