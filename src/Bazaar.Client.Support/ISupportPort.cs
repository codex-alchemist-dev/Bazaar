namespace Bazaar.Client.Support;

/// <summary>
/// The client's seam to the support routes (docs/design/77 section 9.2, <c>ITicketService</c>). The server has no support wire route or
/// Contracts record yet, so a head supplies an implementation through <c>PaneModuleContext.With</c>; without one the pane says it is not
/// connected and sends nothing. Implementations never throw for a server problem: they return the outcome.
/// </summary>
public interface ISupportPort
{
    /// <summary>Who the viewer is and whether they are staff.</summary>
    ValueTask<SupportResult<SupportAccess>> AccessAsync(CancellationToken cancellationToken);

    /// <summary>The tickets the viewer may see: their own, or all of them for staff. Narrowing is the server's job.</summary>
    ValueTask<SupportResult<IReadOnlyList<TicketSummary>>> ListAsync(CancellationToken cancellationToken);

    /// <summary>One thread. A denied read answers <see cref="SupportOutcome.Denied"/>, never an empty thread.</summary>
    ValueTask<SupportResult<TicketThread>> ThreadAsync(string ticketId, CancellationToken cancellationToken);

    /// <summary>Opens a ticket.</summary>
    ValueTask<SupportResult<TicketSummary>> CreateAsync(NewTicket ticket, CancellationToken cancellationToken);

    /// <summary>Adds a message; <paramref name="internalNote"/> is a staff-only note.</summary>
    ValueTask<SupportResult<TicketMessageLine>> PostAsync(string ticketId, string body, bool internalNote, CancellationToken cancellationToken);

    /// <summary>Changes the status.</summary>
    ValueTask<SupportResult<TicketSummary>> ChangeStatusAsync(string ticketId, TicketStatus target, CancellationToken cancellationToken);

    /// <summary>Assigns the ticket to <paramref name="assignee"/> (a principal text), or unassigns it when null.</summary>
    ValueTask<SupportResult<TicketSummary>> AssignAsync(string ticketId, string? assignee, CancellationToken cancellationToken);
}

/// <summary>Reads the open public incidents from the status module. Null means unknown, which the pane says rather than showing "none".</summary>
public interface IOpenIncidentSource
{
    ValueTask<IReadOnlyList<KnownIncident>?> OpenAsync(CancellationToken cancellationToken);
}

/// <summary>Offers links for the report form from where the user is (the current GC, PR or the last crash).</summary>
public interface ICurrentLinkSource
{
    IReadOnlyList<TicketLinkRef> Current();
}
