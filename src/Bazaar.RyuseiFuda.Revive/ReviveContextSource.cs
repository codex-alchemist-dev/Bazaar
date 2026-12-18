using System.Globalization;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;

namespace Bazaar.RyuseiFuda.Revive;

/// <summary>
/// Tells a turn that was woken by a resume item which card it was woken for (docs/design/12, "Resume of stalled In progress cards"
/// [PROPOSED]; docs/design/06, "Context"). It reads the card as it is now and the item's source key, never message text.
/// </summary>
public sealed class ReviveContextSource(TaskService tasks, TimeProvider time) : IContextSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<ContextSourceItem>> ReadAsync(TurnContextRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var items = new List<ContextSourceItem>();
        var seen = new HashSet<Guid>();
        foreach (var item in request.InboxRefs ?? [])
        {
            if (!ReviveKey.TryParse(item.SourceRef, out var taskId, out var n) || !seen.Add(taskId))
            {
                continue;
            }

            if (await tasks.GetTaskAsync(taskId, cancellationToken).ConfigureAwait(false) is not { } card)
            {
                continue;
            }

            var idle = time.GetUtcNow() - card.UpdatedAt;
            var line = string.Create(
                CultureInfo.InvariantCulture,
                $"Card {card.Id:D} \"{card.Title}\" (project {card.ProjectId:D}, column {KanbanText.ToSql(card.State)}, version {card.Version}, discussed in GC {card.OriginGcId:D}).");
            var version = card.Version.ToString(CultureInfo.InvariantCulture);
            items.Add(new ContextSourceItem(card.Id.ToString("D"), version, line, ContextSection.TaskState));
            items.Add(new ContextSourceItem(
                card.Id.ToString("D"),
                version,
                string.Create(
                    CultureInfo.InvariantCulture,
                    request.Profile == HarnessProfile.Freehand
                        ? $"Revive {n}: you own this card and it has not changed for {(int)idle.TotalMinutes} minutes, and nothing else is waiting for you. {line}"
                        : $"Revive {n}: you own this card and it has not changed for {(int)idle.TotalMinutes} minutes, and nothing else is waiting for you. Continue the work, report in the card's GC, and move it with kanban.transition when it is ready for review. If you are blocked, say so in the card's GC. {line}"),
                ContextSection.Inbox));
        }

        return items;
    }
}
