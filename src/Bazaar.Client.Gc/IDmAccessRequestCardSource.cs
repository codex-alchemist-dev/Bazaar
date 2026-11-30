using Bazaar.Contracts.Gc;

namespace Bazaar.Client.Gc;

/// <summary>What a person can do with a DM access request card.</summary>
public enum DmAccessCardAction
{
    /// <summary>Grant a pending request. Offered to the owner (and to DM members when the operator allows it).</summary>
    Approve,

    /// <summary>Refuse a pending request.</summary>
    Deny,

    /// <summary>Withdraw an approved request so it no longer grants a read.</summary>
    Revoke,
}

/// <summary>
/// Where the client gets DM access request cards, and how it acts on them (docs/design/01-gc-data-model.md, DM owner-read flow
/// [PROPOSED]; routes in <see cref="DmAccessRoutes"/>). The head supplies the implementation, usually over the authenticated HTTP
/// connection; the card pane and the dashboard read it and never talk to the server themselves. The server decides who may act: a
/// refused call throws, and the card source never grants anything on its own.
/// </summary>
public interface IDmAccessRequestCardSource
{
    /// <summary>The pending requests for a DM, oldest first. The server refuses anyone who may not decide them.</summary>
    Task<IReadOnlyList<DmAccessRequestCard>> ListPendingAsync(Guid gcId, CancellationToken cancellationToken = default);

    /// <summary>Asks to read a DM the caller is not in. A repeat while one is pending returns the pending request.</summary>
    Task<DmAccessRequestCard> RequestAsync(Guid gcId, CancellationToken cancellationToken = default);

    /// <summary>Applies <paramref name="action"/> to a request and returns the request as the server now holds it.</summary>
    Task<DmAccessRequestCard> ActAsync(Guid gcId, Guid requestId, DmAccessCardAction action, CancellationToken cancellationToken = default);
}
