using Bazaar.Ex.Head;

namespace Bazaar.Client.Gc;

/// <summary>
/// The GC list as the rail commands of doc 100 section 3.5 read it, shared by the desktop heads: <c>ngc1</c> and <c>3ngc</c> open a row,
/// <c>topgc</c> the chat with the newest entry, <c>unread</c> the first chat with entries past its cursor. Indexes count the rail's rows
/// as it shows them (<see cref="GcListViewModel.Rows"/>: pinned, then direct messages, then groups), the same order as the rail's
/// <see cref="GcListViewModel.Selection"/>, so the key layer selects the row it opens. A row whose unread count is unknown (no cursor
/// yet) counts as read. Use it on the UI thread.
/// </summary>
public sealed class GcListChatRail : IMnemonicChatRail
{
    private readonly GcListViewModel _list;

    /// <param name="list">The head's GC list, the one its rail shows.</param>
    public GcListChatRail(GcListViewModel list) => _list = list ?? throw new ArgumentNullException(nameof(list));

    /// <inheritdoc />
    public int Count => _list.Rows.Count;

    /// <inheritdoc />
    public bool Open(int index) => index >= 0 && index < _list.Rows.Count && _list.Choose(_list.Rows[index].GcId);

    /// <inheritdoc />
    public int MostRecentIndex()
    {
        var rows = _list.Rows;
        var best = -1;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].LastActivity is { } at && (best < 0 || at > rows[best].LastActivity))
            {
                best = i;
            }
        }

        return best;
    }

    /// <inheritdoc />
    public int FirstUnreadIndex()
    {
        var rows = _list.Rows;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].UnreadCount is > 0)
            {
                return i;
            }
        }

        return -1;
    }
}
