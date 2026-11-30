using Bazaar.Michi;

namespace Bazaar.Client.Support;

/// <summary>
/// The "Report a problem" tour (docs/design/77 section 11.3), as data for Michi (doc 45). Step text is held as localisation keys; the anchors
/// are the Support mnemonics. It adds no banner and no sound: whether Michi nags after a skip, stores progress on the server or respects
/// reduced motion is Michi's business, listed as requests in doc 77 section 11.3.
/// </summary>
public static class SupportTours
{
    /// <summary>The tour id.</summary>
    public const string ReportAProblemId = "support.report-a-problem";

    /// <summary>The tour: open the report form, check known incidents, describe, link, send, then find the ticket.</summary>
    public static TourDefinition ReportAProblem { get; } = TourDefinition.Create(
        ReportAProblemId,
        [
            new TourStep("open", "support.tour.open.title", "support.tour.open.body", "supn"),
            new TourStep("known-incidents", "support.tour.incidents.title", "support.tour.incidents.body", "supn"),
            new TourStep("describe", "support.tour.describe.title", "support.tour.describe.body", "supn"),
            new TourStep("links", "support.tour.links.title", "support.tour.links.body", "supn"),
            new TourStep("send", "support.tour.send.title", "support.tour.send.body", "supn"),
            new TourStep("track", "support.tour.track.title", "support.tour.track.body", "sup"),
        ]);
}
