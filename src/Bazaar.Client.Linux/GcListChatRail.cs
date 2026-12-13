using Bazaar.Client.Gc;
using Bazaar.Ex.Head;

namespace Bazaar.Client.Linux;

/// <summary>
/// The GC list as the rail commands of doc 100 section 3.5 read it: <c>ngc1</c> and <c>3ngc</c> open a row, <c>topgc</c> the chat with
/// the newest entry, <c>unread</c> the first chat with entries past its cursor. A row whose unread count is unknown (no cursor yet)
/// counts as read. Use it on the UI thread.
/// </summary>
internal sealed class GcListChatRail(GcListViewModel list) : IMnemonicChatRail
{
    public int Count => list.Items.Count;

    public bool Open(int index) => index >= 0 && index < list.Items.Count && list.Choose(list.Items[index].GcId);

    public int MostRecentIndex()
    {
        var best = -1;
        for (var i = 0; i < list.Items.Count; i++)
        {
            if (list.Items[i].LastActivity is { } at && (best < 0 || at > list.Items[best].LastActivity))
            {
                best = i;
            }
        }

        return best;
    }

    public int FirstUnreadIndex()
    {
        for (var i = 0; i < list.Items.Count; i++)
        {
            if (list.Items[i].UnreadCount is > 0)
            {
                return i;
            }
        }

        return -1;
    }
}
