namespace Bazaar.Server.Dashboard;

/// <summary>The caller of the dashboard query, as the host resolved it from the authenticated principal.</summary>
/// <param name="Id">The principal id.</param>
/// <param name="Kind">The principal kind: <c>owner</c>, <c>agent</c> or <c>human</c>.</param>
public sealed record DashboardViewer(Guid Id, string Kind)
{
    public bool IsOwner => Kind == "owner";
}

/// <summary>One labelled figure. Values are strings; a count is a plain integer such as "3" (the client shows it as a badge).</summary>
public sealed record DashboardItem(string Label, string Value);

/// <summary>One titled section of the start screen.</summary>
public sealed record DashboardSectionResult(string Title, IReadOnlyList<DashboardItem> Items);

/// <summary>The ids of the sections doc 27 names, in its default order (setting <c>client.dashboard.order</c>).</summary>
public static class DashboardSectionIds
{
    public const string AwaitingYou = "awaiting_you";
    public const string UnreadMentions = "unread_mentions";
    public const string AgentsKanban = "agents_kanban";
    public const string BuildHealthUsage = "build_health_usage";

    /// <summary>The default order (doc 27, settings table).</summary>
    public static IReadOnlyList<string> DefaultOrder { get; } = [AwaitingYou, UnreadMentions, AgentsKanban, BuildHealthUsage];
}
