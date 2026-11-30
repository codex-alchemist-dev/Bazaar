using Bazaar.Contracts.Panes;
using Bazaar.Server.Memory.Access;
using Bazaar.Server.Twin.Prose;

namespace Bazaar.Server.Twin;

/// <summary>
/// Produces the Twin pane for a viewer (doc 25 "Pane models"; doc 08 "Project areas"). The owner sees every project that has facts.
/// An agent or a human member sees only the projects <see cref="IProjectMembership"/> lists for them. With no membership source, or
/// for any other principal, the viewer sees no project (fail closed). A fact quarantined at T0 is shown to the owner only.
/// </summary>
public sealed class TwinPaneService(
    ITwinFactStore facts,
    ITwinPageReader pages,
    ITwinProjectTitles titles,
    IProjectMembership? membership = null) : ITwinPane
{
    /// <inheritdoc />
    public async Task<PaneDescriptor> BuildAsync(TwinViewer viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);

        var visible = await VisibleProjectsAsync(viewer, ct).ConfigureAwait(false);
        var cards = new List<TwinProjectCard>(visible.Count);
        foreach (var project in visible)
        {
            var projectFacts = (await facts.ListAsync(project, ct).ConfigureAwait(false))
                .Where(f => viewer.Kind == TwinViewerKind.Owner || f.Trust != TwinTrust.Quarantined)
                .ToArray();
            var projectPages = await ReadPagesAsync(project, ct).ConfigureAwait(false);
            var title = await titles.TitleAsync(project, ct).ConfigureAwait(false);
            cards.Add(new TwinProjectCard(project, string.IsNullOrWhiteSpace(title) ? project : title, projectFacts, projectPages));
        }

        return TwinPaneBuilder.Build(cards);
    }

    private async Task<IReadOnlyList<string>> VisibleProjectsAsync(TwinViewer viewer, CancellationToken ct)
    {
        var all = await facts.ListProjectsAsync(ct).ConfigureAwait(false);
        if (viewer.Kind == TwinViewerKind.Owner)
        {
            return all;
        }

        if (membership is null || ToPrincipal(viewer) is not { } principal)
        {
            return [];
        }

        var member = membership.ProjectsOf(principal);
        return all.Where(member.Contains).ToArray();
    }

    private async Task<IReadOnlyList<TwinPageView>> ReadPagesAsync(string project, CancellationToken ct)
    {
        try
        {
            return await pages.ReadPagesAsync(project, ct).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            // A project id that is not a safe path segment has no Vault folder.
            return [];
        }
    }

    private static VaultPrincipal? ToPrincipal(TwinViewer viewer)
    {
        try
        {
            return viewer.Kind switch
            {
                TwinViewerKind.Agent => VaultPrincipal.Agent(viewer.Id),
                TwinViewerKind.Member => VaultPrincipal.MemberHuman(viewer.Id),
                _ => null,
            };
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
