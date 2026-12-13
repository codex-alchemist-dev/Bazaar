using Bazaar.Client.Focus;

namespace Bazaar.Ex.Head;

/// <summary>
/// The navigation commands of doc 100 section 3.5 that act on the rail: <c>ngc1</c> and <c>mgc1</c> open the first chat (a count picks
/// the row, so <c>3ngc</c> opens the third), <c>topgc</c> opens the chat with the most recent activity, and <c>unread</c> opens the first
/// chat with unread messages, or the Dashboard when none has. Each moves the keyboard to the chat region. The rail's
/// <see cref="ISelectable"/> is used when it is registered; otherwise the head's <see cref="IMnemonicChatRail"/> opens the row.
/// A command this cannot carry out is left to the head, which shows its pane as before.
/// </summary>
internal sealed class MnemonicNavigation(MnemonicKeyTargets targets)
{
    /// <summary>
    /// Runs <paramref name="commandId"/> when it is a rail command and the rail can do it. Returns false to leave the command to the head.
    /// <paramref name="followUp"/> names a command the head should run instead (the Dashboard for <c>unread</c> with nothing unread).
    /// </summary>
    public bool TryRun(string commandId, int count, out string? followUp)
    {
        followUp = null;
        switch (commandId)
        {
            case NavigationDefaults.GcFirstCommandId:
                return OpenRow(Math.Max(count, 1) - 1);

            case NavigationDefaults.GcTopCommandId when targets.ChatRail is { } rail:
                var top = rail.MostRecentIndex();
                if (top < 0)
                {
                    targets.StatusBar.Notice = "No chat has any activity yet";
                    return true;
                }

                return OpenRow(top);

            case NavigationDefaults.UnreadCommandId when targets.ChatRail is { } rail:
                var unread = rail.FirstUnreadIndex();
                if (unread < 0)
                {
                    followUp = NavigationDefaults.DashboardCommandId;
                    return true;
                }

                return OpenRow(unread);

            default:
                return false;
        }
    }

    // Selects and opens row index of the rail, then moves to the chat region. False when there is no rail to open it in.
    private bool OpenRow(int index)
    {
        var selectable = targets.Regions.SelectableOf(FocusRegion.Rail);
        var rail = targets.ChatRail;
        // A rail selectable registered before its rows bind counts as missing while the GC list already has chats.
        var count = selectable is { Count: > 0 } ? selectable.Count : rail?.Count ?? selectable?.Count ?? -1;
        if (count < 0)
        {
            return false;
        }

        if (index >= count)
        {
            targets.StatusBar.Notice = count == 0
                ? "The rail has no chats yet"
                : $"There is no chat {index + 1} in the rail; it has {count}";
            return true;
        }

        if (selectable is not null && selectable.Count > index)
        {
            selectable.Select(index);
            selectable.Activate();
        }
        else if (rail is null || !rail.Open(index))
        {
            targets.StatusBar.Notice = "That chat could not be opened";
            return true;
        }

        targets.Regions.Focus(FocusRegion.Chat);
        return true;
    }
}
