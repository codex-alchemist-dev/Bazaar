using Avalonia.Controls;
using Bazaar.Client.Chat.Avalonia;
using Bazaar.Client.Focus;
using Bazaar.Client.Gc;
using Bazaar.Client.Shell;
using Bazaar.Ex.Head;

namespace Bazaar.Client.Windows;

/// <summary>
/// The GC rail of the Windows shell (doc 100 sections 2, 3.3 and 3.5), wired as the Linux head wires it: the rail's selection is the
/// <see cref="FocusRegion.Rail"/> selectable, so <c>j</c>, <c>k</c>, <c>gg</c>, <c>G</c> and Enter move through and open chats, and the
/// shared <see cref="GcListChatRail"/> lets <c>ngc1</c>, <c>3ngc</c>, <c>topgc</c> and <c>unread</c> open real rows. The columns put
/// the rail, the chat it has open and the pane area over the status bar the key layer writes.
/// </summary>
internal sealed class WindowsRail
{
    private WindowsRail(RegionMap regions, IMnemonicChatRail chatRail, ShellColumns columns)
    {
        Regions = regions;
        ChatRail = chatRail;
        Columns = columns;
    }

    /// <summary>The shell's regions, with the rail's selection registered for <see cref="FocusRegion.Rail"/>.</summary>
    public RegionMap Regions { get; }

    /// <summary>The GC list as the rail commands read it; the key layer's <see cref="MnemonicKeyTargets.ChatRail"/>.</summary>
    public IMnemonicChatRail ChatRail { get; }

    /// <summary>The rail, the chat and the pane area side by side when wide, one at a time when compact, over the status bar.</summary>
    public ShellColumns Columns { get; }

    /// <summary>Builds the rail half of the shell around <paramref name="list"/>. Call on the UI thread.</summary>
    /// <param name="list">The head's GC list.</param>
    /// <param name="chats">Draws the open chat; null shows the plain chat view.</param>
    /// <param name="paneArea">The pane area: the layout's tabs, or the pane a command opens.</param>
    /// <param name="statusBar">The status bar model the key layer writes.</param>
    public static WindowsRail Compose(GcListViewModel list, IChatViewFactory? chats, Control? paneArea, StatusBarModel statusBar)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(statusBar);

        var regions = new RegionMap();
        regions.Register(FocusRegion.Rail, list.Selection);
        var columns = new ShellColumns(GcPaneView.Rail(list), GcPaneView.Conversation(list, chats), paneArea, statusBar, regions);
        return new WindowsRail(regions, new GcListChatRail(list), columns);
    }
}
