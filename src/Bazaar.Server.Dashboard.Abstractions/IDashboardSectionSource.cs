namespace Bazaar.Server.Dashboard;

/// <summary>
/// One pluggable section of the "since last seen" dashboard (docs/design/28, Start screen). A feature module registers one of
/// these for the figures it owns; the Dashboard module assembles whatever is registered, so any subset still works.
/// </summary>
public interface IDashboardSectionSource
{
    /// <summary>The section id, one of <see cref="DashboardSectionIds"/> or a module's own id.</summary>
    string SectionId { get; }

    /// <summary>
    /// Reads the section for <paramref name="viewer"/>. <paramref name="since"/> is the optional client "last seen" time; a source whose
    /// own read position is authoritative (for example GC read state) may ignore it. Null means the section has nothing to show.
    /// Counters only: never message bodies (doc 27, offline dashboard rule).
    /// </summary>
    Task<DashboardSectionResult?> ReadAsync(DashboardViewer viewer, DateTimeOffset? since, CancellationToken ct);
}

/// <summary>
/// Reads the install setting <c>client.dashboard.order</c> (list of section ids). Optional: when no implementation is registered the
/// assembler uses <see cref="DashboardSectionIds.DefaultOrder"/>. Null from <see cref="GetAsync"/> also means the default.
/// </summary>
public interface IDashboardOrderReader
{
    Task<IReadOnlyList<string>?> GetAsync(CancellationToken ct);
}
