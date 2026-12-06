using Avalonia.Controls;
using Bazaar.Client.Layout;
using Bazaar.Client.Panes.Abstractions;
using Cdax.Rubedo.Rules;

namespace Bazaar.Client.LayoutHost;

/// <summary>What a head gets back from <see cref="HeadLayout.Build"/>.</summary>
/// <param name="View">The rendered layout, or null when no layout applies and the head keeps its pager behaviour.</param>
/// <param name="FirstKind">The kind of the first pane in the placed tree, or null when there is none.</param>
/// <param name="Placement">The placed tree the view was rendered from, or null with the view.</param>
public sealed record HeadLayoutResult(Control? View, string? FirstKind, LayoutPlacement? Placement);

/// <summary>
/// Shared head wiring for the layout document (doc 41 sections 4.9 and 4.12): the person's document wins when it has a slot for
/// this device, then the company default baked into the build, which here is generated from the pane kinds the head names and
/// the registry provides. Where neither yields a tree the head keeps its pager. Desktop heads select the slot with
/// device class <c>desktop</c>, display <c>single</c> and posture <c>unfolded</c> (a desktop window is a flat posture, doc 93).
/// </summary>
public static class HeadLayout
{
    /// <summary>The file name of the person's layout document inside a head's data directory (a local cache of the person-scope document).</summary>
    public const string UserLayoutFileName = "layout.json";

    public const string DeviceClass = "desktop";
    public const string Display = "single";
    public const string Posture = "unfolded";

    /// <summary>Width the rules are evaluated at before the window has a size: the wide desktop layout (doc 41 section 4.9, 1200 px).</summary>
    public const decimal DefaultWidthDp = 1200;

    /// <summary>
    /// The baked default: one tab per kind, in order, keeping only the kinds that <paramref name="isKnownPaneKind"/> accepts so the
    /// default never shows a placeholder for a module the head does not ship. Null when none is known.
    /// </summary>
    public static LayoutDocument? DefaultDocument(IEnumerable<string> paneKinds, Func<string, bool> isKnownPaneKind)
    {
        ArgumentNullException.ThrowIfNull(paneKinds);
        ArgumentNullException.ThrowIfNull(isKnownPaneKind);

        var leaves = paneKinds
            .Distinct(StringComparer.Ordinal)
            .Where(isKnownPaneKind)
            .Select(kind => new LayoutNode(null, [], kind, kind, null))
            .ToList();
        if (leaves.Count == 0)
        {
            return null;
        }

        var root = new LayoutNode("tabs", leaves, null, null, null);
        return new LayoutDocument(
            LayoutVocabulary.SchemaVersion,
            "Default",
            [],
            [new LayoutSlot(LayoutVocabulary.Any, LayoutVocabulary.Any, LayoutVocabulary.Any, root)]);
    }

    /// <summary>
    /// Reads and validates the person's layout file. Null when the file is absent or invalid; an invalid file is reported once and
    /// never blocks the start (the baked default applies).
    /// </summary>
    public static LayoutDocument? LoadUserLayout(string path, Action<string>? report = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            LayoutLoadResult result = LayoutValidator.Validate(File.ReadAllText(path));
            if (result.Document is null)
            {
                report?.Invoke($"layout: ignoring '{path}': {string.Join("; ", result.Issues.Select(i => $"{i.Path} {i.Code}"))}");
            }

            return result.Document;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report?.Invoke($"layout: could not read '{path}': {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Places and renders the layout. Never throws for a bad layout: a null <see cref="HeadLayoutResult.View"/> means the head
    /// keeps its pager behaviour. Unknown pane kinds render as placeholder cards; hidden nodes are omitted.
    /// </summary>
    /// <param name="registry">The head's composed pane registry.</param>
    /// <param name="user">The person's layout, or null.</param>
    /// <param name="defaultKinds">Pane kinds for the baked default, in tab order.</param>
    /// <param name="report">Receives layout issues and pane build failures.</param>
    /// <param name="emptyModel">The valid empty model for a pane kind, for panes the layout gives no model.</param>
    /// <param name="liveModel">Reads a pane kind's model from the server, or null for a kind with no feed (see <see cref="LayoutRenderer"/>).</param>
    /// <param name="widthDp">The window width the <c>visibleWhen</c> rules see.</param>
    public static HeadLayoutResult Build(PaneRegistry registry, LayoutDocument? user, IEnumerable<string> defaultKinds, Action<string>? report = null, decimal widthDp = DefaultWidthDp, Func<string, System.Text.Json.JsonElement>? emptyModel = null, Func<string, Task<System.Text.Json.JsonElement>?>? liveModel = null, Bazaar.Client.Abstractions.Panes.PaneRefresh? refresh = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(defaultKinds);

        var context = RubedoContext.ForDevice(DeviceClass, Display, Posture, widthDp, 800, 1m, false, false, "dark");
        LayoutDocument? baked = DefaultDocument(defaultKinds, registry.Contains);
        LayoutPlacement placement = LayoutSelection.Place(user, baked, DeviceClass, Display, Posture, registry.Contains, context);
        foreach (LayoutIssue issue in placement.Issues)
        {
            report?.Invoke($"layout: {issue.Path} {issue.Code}: {issue.Message}");
        }

        if (placement.Root is null)
        {
            return new HeadLayoutResult(null, null, null);
        }

        Control view = new LayoutRenderer(registry, report, emptyModel, liveModel, refresh).Render(placement.Root);
        return new HeadLayoutResult(view, FirstPaneKind(placement.Root), placement);
    }

    private static string? FirstPaneKind(PlacedNode node)
    {
        if (node.Kind == PlacedKind.Pane)
        {
            return node.PaneKind;
        }

        return node.Children.Select(FirstPaneKind).FirstOrDefault(k => k is not null);
    }
}
