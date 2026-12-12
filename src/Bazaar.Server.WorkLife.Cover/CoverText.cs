using System.Globalization;
using Bazaar.Server.TeamChat;

namespace Bazaar.Server.WorkLife.Cover;

/// <summary>The words of the cover's hand-over message and the no-cover notice (docs/design/09, "Cover takes mentions in the open"). Names and ids only.</summary>
public static class CoverText
{
    /// <summary>The message that pings the cover.</summary>
    public static IReadOnlyList<PingPart> HandOver(CoverItem item, Guid coverId, string coverName) =>
    [
        PingPart.Mention(coverId, coverName),
        PingPart.Text(string.Create(
            CultureInfo.InvariantCulture,
            $", covering for {item.AgentName} ({item.Reason}): {item.AgentName} was mentioned here at line {item.Seq} and cannot answer it. Please answer it for them in this chat, and start your reply with \"Covering for {item.AgentName}:\" so everyone knows who is speaking.")),
    ];

    /// <summary>The notice when nobody can cover. It mentions no one.</summary>
    public static IReadOnlyList<PingPart> NoCover(CoverItem item) =>
    [
        PingPart.Text(string.Create(
            CultureInfo.InvariantCulture,
            $"{item.AgentName} is {item.Reason} and nobody is covering for them. Their mention at line {item.Seq} waits.")),
    ];
}
