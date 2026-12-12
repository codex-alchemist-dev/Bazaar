using Avalonia.Data.Converters;

namespace Bazaar.Client.Chat;

/// <summary>
/// How a message row shows its author (doc 01 Discord-style rows, doc 93 badges): the name without the timeline's <c>[agent]</c>
/// marker, and an <c>agent</c> badge in its place when the server gave the author no role. The marker stays in
/// <see cref="Abstractions.ChatLine.Author"/> for text heads (terminal, screen reader), which have no badge to draw.
/// </summary>
public static class ChatAuthorLabels
{
    /// <summary>The marker <see cref="ChatTimeline"/> appends to an agent's name.</summary>
    public const string AgentMarker = " [agent]";

    /// <summary>The author's name without the agent marker.</summary>
    public static FuncValueConverter<string?, string?> Name { get; } = new(author => StripMarker(author));

    /// <summary>True when the author is an agent and the row has no role badge of its own (values: author, has-role).</summary>
    public static FuncMultiValueConverter<object?, bool> AgentWithoutRole { get; } = new(values =>
    {
        var list = values.ToList();
        return list.Count == 2 && list[0] is string author && IsAgent(author) && list[1] is false;
    });

    /// <summary>True when <paramref name="author"/> carries the agent marker.</summary>
    public static bool IsAgent(string? author) => author?.EndsWith(AgentMarker, StringComparison.Ordinal) == true;

    /// <summary>Removes the agent marker from <paramref name="author"/>, if it has one.</summary>
    public static string? StripMarker(string? author) => IsAgent(author) ? author![..^AgentMarker.Length] : author;
}
