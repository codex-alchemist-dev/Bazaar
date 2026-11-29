namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>A dependency edge: <see cref="From"/> must finish before <see cref="To"/>.</summary>
/// <param name="From">The task the edge leaves.</param>
/// <param name="To">The task the edge enters.</param>
public readonly record struct KanbanEdge(string From, string To);
