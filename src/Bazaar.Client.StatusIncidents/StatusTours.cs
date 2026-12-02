using Bazaar.Michi;

namespace Bazaar.Client.StatusIncidents;

/// <summary>
/// The "Publish a status update" tour (docs/design/77 section 11.3), as data for Michi (doc 45). Step text is held as localisation keys; the
/// anchors are the Status incidents mnemonics. The steps follow the pane's own order: pick a draft, write, lint, preview, publish.
/// </summary>
public static class StatusTours
{
    /// <summary>The tour id.</summary>
    public const string PublishAStatusUpdateId = "status-incidents.publish-a-status-update";

    /// <summary>The tour.</summary>
    public static TourDefinition PublishAStatusUpdate { get; } = TourDefinition.Create(
        PublishAStatusUpdateId,
        [
            new TourStep("open", "status.tour.open.title", "status.tour.open.body", "stat"),
            new TourStep("draft", "status.tour.draft.title", "status.tour.draft.body", "stat"),
            new TourStep("lint", "status.tour.lint.title", "status.tour.lint.body", "statp"),
            new TourStep("preview", "status.tour.preview.title", "status.tour.preview.body", "statp"),
            new TourStep("publish", "status.tour.publish.title", "status.tour.publish.body", "statp"),
            new TourStep("sinks", "status.tour.sinks.title", "status.tour.sinks.body", "stat"),
        ]);
}
