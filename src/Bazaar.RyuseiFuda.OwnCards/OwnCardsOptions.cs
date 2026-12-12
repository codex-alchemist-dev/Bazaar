namespace Bazaar.RyuseiFuda.OwnCards;

/// <summary>Operator configuration under <c>Bazaar:OwnCards</c> (docs/design/12, "Own open cards" [PROPOSED]).</summary>
public sealed class OwnCardsOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:OwnCards";

    /// <summary>The most cards the task-state section lists. Default 10; below 1 is treated as 1.</summary>
    public int MaxCardsInContext { get; set; } = 10;

    /// <summary>The most cards <c>kanban.list_mine</c> returns when the caller names no limit. Default 20.</summary>
    public int DefaultToolLimit { get; set; } = 20;

    /// <summary>The most cards <c>kanban.list_mine</c> may return at all. Default 50.</summary>
    public int MaxToolLimit { get; set; } = 50;
}
