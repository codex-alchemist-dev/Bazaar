namespace Bazaar.Client.StatusIncidents;

/// <summary>
/// The client's seam to the status-incidents routes (docs/design/77 section 11.2, <c>IIncidentService</c> and the component store). The
/// server has no status wire route or Contracts record yet, so a head supplies an implementation through <c>PaneModuleContext.With</c>;
/// without one the pane says it is not connected and publishes nothing. Implementations never throw for a server problem.
/// </summary>
public interface IStatusIncidentsPort
{
    /// <summary>Components, drafts, maintenance, sink freshness and the viewer's rights.</summary>
    ValueTask<StatusResult<StatusOverview>> OverviewAsync(CancellationToken cancellationToken);

    /// <summary>Runs the public-text linter over <paramref name="message"/>. The server's linter is the only one; the client does not guess.</summary>
    ValueTask<StatusResult<LintReport>> LintAsync(Guid incidentId, string message, CancellationToken cancellationToken);

    /// <summary>Saves a draft update as a new revision. A published update cannot be edited, so this is for drafts only.</summary>
    ValueTask<StatusResult<DraftIncident>> SaveUpdateAsync(Guid incidentId, int seq, PhaseKind phase, string message, CancellationToken cancellationToken);

    /// <summary>The exact public page for the draft as it now stands, and the diff from the last snapshot.</summary>
    ValueTask<StatusResult<PublishPreview>> PreviewAsync(Guid incidentId, CancellationToken cancellationToken);

    /// <summary>Publishes the draft. <paramref name="contentHash"/> is the hash of the preview the person saw; the server refuses a mismatch.</summary>
    ValueTask<StatusResult<DraftIncident>> PublishAsync(Guid incidentId, string contentHash, CancellationToken cancellationToken);
}
