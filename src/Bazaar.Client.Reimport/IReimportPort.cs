namespace Bazaar.Client.Reimport;

/// <summary>
/// The client's seam to the re-import routes (docs/design/76 section 7, <c>IReimportService</c>). The server has no re-import wire route or
/// Contracts namespace <c>Reimport</c> yet, so a head supplies an implementation through <c>PaneModuleContext.With</c>; without one the pane
/// says it is not connected and decides nothing. Implementations never throw for a server problem. The actor of a decision is the
/// authenticated viewer; the client never names one.
/// </summary>
public interface IReimportPort
{
    /// <summary>The viewer's sessions that still wait for review, so a closed pane can resume.</summary>
    ValueTask<ReimportResult<IReadOnlyList<SessionInfo>>> OpenSessionsAsync(CancellationToken cancellationToken);

    /// <summary>One session with its conflicts.</summary>
    ValueTask<ReimportResult<SessionView>> GetAsync(Guid sessionId, CancellationToken cancellationToken);

    /// <summary>
    /// Records one decision. <paramref name="observedOurs"/> is the ours value the person saw; the server refuses with
    /// <see cref="ReimportOutcome.Stale"/> if it has changed, so a decision is never applied against an ours the person did not see.
    /// </summary>
    ValueTask<ReimportResult<SessionView>> DecideAsync(Guid conflictId, ConflictChoice choice, string? manualValue, string? observedOurs, CancellationToken cancellationToken);

    /// <summary>Commits the session once every conflict has a decision.</summary>
    ValueTask<ReimportResult<SessionView>> CommitAsync(Guid sessionId, CancellationToken cancellationToken);
}
