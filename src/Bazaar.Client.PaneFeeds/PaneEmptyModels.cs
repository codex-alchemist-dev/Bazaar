using System.Text.Json;
using Bazaar.Client.RyuseiFuda.Feeds;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.PaneFeeds;

/// <summary>
/// The model a head opens a pane with when the server has none to give. The four RyuseiFuda panes get their valid empty shape, so
/// they show an empty state rather than their error view; the Dashboard gets no sections, the data panes (Org, Calendar, Health, Hive, Archive, Twin and the rest) get empty lists, the Vault search an unset vault so it opens as an empty search box; the Git panes and the Git Solar System name a provider and repository only the user can give, so they have no empty model; every other kind keeps the bare <c>{}</c> it always had.
/// </summary>
public static class PaneEmptyModels
{
    /// <summary>The empty model for <paramref name="kind"/>.</summary>
    public static JsonElement For(string kind)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        return kind switch
        {
            PaneKinds.Kanban => RyuseiFudaEmptyModels.Kanban,
            PaneKinds.Roadmap => RyuseiFudaEmptyModels.Roadmap,
            PaneKinds.Workday => RyuseiFudaEmptyModels.Workday,
            PaneKinds.RyuseiSchedule => RyuseiFudaEmptyModels.RyuseiSchedule,
            PaneKinds.Dashboard => DashboardEmpty,
            PaneKinds.VaultSearch => VaultEmpty,
            PaneKinds.Org => OrgEmpty,
            PaneKinds.Calendar => CalendarEmpty,
            PaneKinds.InterruptStack => InterruptStackEmpty,
            PaneKinds.AgentAnalytics => AgentAnalyticsEmpty,
            PaneKinds.CommunityDrafts => CommunityDraftsEmpty,
            PaneKinds.Health => HealthEmpty,
            PaneKinds.Hive => HiveEmpty,
            PaneKinds.Archive => ArchiveEmpty,
            PaneKinds.Twin => TwinEmpty,
            PaneKinds.CompanyMemory => CompanyMemoryEmpty,
            PaneKinds.MailQuarantine => MailQuarantineEmpty,
            PaneKinds.MailMailbox => MailMailboxEmpty,
            PaneKinds.MailApproval => MailApprovalEmpty,
            PaneKinds.MailDns => MailDnsEmpty,
            _ => EmptyObject,
        };
    }

    private static JsonElement DashboardEmpty { get; } = JsonElement.Parse("""{"sections":[]}""");

    private static JsonElement VaultEmpty { get; } = JsonElement.Parse("""{"vault":"00000000-0000-0000-0000-000000000000"}""");

    private static JsonElement OrgEmpty { get; } = JsonElement.Parse("""{"projects":[],"agents":[],"edges":[]}""");

    private static JsonElement CalendarEmpty { get; } = JsonElement.Parse("""{"displayTimezone":"viewer","events":[]}""");

    private static JsonElement InterruptStackEmpty { get; } = JsonElement.Parse("""{"agents":[]}""");

    private static JsonElement AgentAnalyticsEmpty { get; } = JsonElement.Parse("""{"company":{},"agents":[]}""");

    private static JsonElement CommunityDraftsEmpty { get; } = JsonElement.Parse("""{"cards":[]}""");

    private static JsonElement HealthEmpty { get; } = JsonElement.Parse("""{"projects":[]}""");

    private static JsonElement HiveEmpty { get; } = JsonElement.Parse("""{"reviewDays":0,"grants":[],"copies":[]}""");

    private static JsonElement ArchiveEmpty { get; } = JsonElement.Parse("""{"chapters":[]}""");

    private static JsonElement TwinEmpty { get; } = JsonElement.Parse("""{"projects":[]}""");

    private static JsonElement CompanyMemoryEmpty { get; } = JsonElement.Parse("""{"decisions":[],"links":[]}""");

    private static JsonElement MailQuarantineEmpty { get; } = JsonElement.Parse("""{"digest":{"held":0,"released":0,"purged":0,"reported":0},"items":[]}""");

    private static JsonElement MailMailboxEmpty { get; } = JsonElement.Parse("""{"messages":[]}""");

    private static JsonElement MailApprovalEmpty { get; } = JsonElement.Parse("""{"from":"","recipients":[],"subject":"","body":"","footerPreview":"","reason":""}""");

    private static JsonElement MailDnsEmpty { get; } = JsonElement.Parse("""{"rows":[]}""");

    private static JsonElement EmptyObject { get; } = JsonElement.Parse("{}");
}
