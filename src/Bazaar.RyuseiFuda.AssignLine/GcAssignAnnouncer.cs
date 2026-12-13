using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.GcPing;
using Microsoft.Extensions.Logging;

namespace Bazaar.RyuseiFuda.AssignLine;

/// <summary>
/// Posts the visible assignment line (docs/design/12, "Visible assignment line" [PROPOSED]) as one system message in the card's origin GC that
/// mentions the agent, through <see cref="IGcPinger"/>. The pinger is resolved on use because module order is not guaranteed.
/// </summary>
public sealed partial class GcAssignAnnouncer(Func<IGcPinger?> pinger, ILogger<GcAssignAnnouncer> logger) : IAssignAnnouncer
{
    /// <summary>The longest title or reason shown, so a long card cannot flood the chat.</summary>
    public const int MaxFieldChars = 160;

    /// <inheritdoc />
    public async Task AnnounceAsync(AssignAnnouncement announcement, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(announcement);
        if (pinger() is not { } ping)
        {
            LogNoPinger(announcement.TaskId);
            return;
        }

        try
        {
            var roster = await ping.MembersAsync(announcement.GcId, ct).ConfigureAwait(false);
            var by = ActorText(announcement.Actor, roster);
            var title = Clip(announcement.Title);
            var reason = string.IsNullOrWhiteSpace(announcement.Reason) ? null : Clip(announcement.Reason);
            var verb = announcement.Kind == AssignAnnouncementKind.Resumed ? "is asked to resume" : "assigned";
            List<PingPart> parts = announcement.Kind == AssignAnnouncementKind.Resumed
                ? [PingPart.Mention(announcement.Agent, "an agent"), PingPart.Text($" {verb} \"{title}\" (still In progress)")]
                : [PingPart.Mention(announcement.Agent, "an agent"), PingPart.Text($" {verb} \"{title}\" by {by}")];
            if (reason is not null)
            {
                parts.Add(PingPart.Text(": " + reason));
            }

            await ping.PostAsync(announcement.GcId, announcement.Agent, announcement.Key, parts, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogFailed(ex, announcement.TaskId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Assignment line for card {Task} not posted: no GC pinger on this host.")]
    private partial void LogNoPinger(Guid task);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Assignment line for card {Task} failed; the assignment stands.")]
    private partial void LogFailed(Exception ex, Guid task);

    private static string ActorText(TaskActor actor, Bazaar.Server.Agents.Turns.Posting.GcMentionRoster roster) => actor.Kind switch
    {
        TaskActorKind.Owner => "the owner",
        TaskActorKind.System => "the system",
        _ => roster.ActiveMembers.FirstOrDefault(m => m.PrincipalId == actor.Id) is { Handle.Length: > 0 } m ? m.Handle : "a teammate",
    };

    private static string Clip(string text)
    {
        var one = text.ReplaceLineEndings(" ").Trim();
        return one.Length <= MaxFieldChars ? one : one[..MaxFieldChars] + "...";
    }
}
