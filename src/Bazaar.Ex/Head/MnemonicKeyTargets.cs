using Avalonia.Controls;
using Bazaar.Client.Focus;
using Bazaar.Client.Shell;

namespace Bazaar.Ex.Head;

/// <summary>
/// The GC list as the navigation commands of doc 100 section 3.5 need it, for a head whose rail has not registered an
/// <see cref="ISelectable"/> yet or whose rail cannot say which chat is newest or unread.
/// </summary>
public interface IMnemonicChatRail
{
    /// <summary>How many chats the list holds now.</summary>
    int Count { get; }

    /// <summary>Opens the chat at <paramref name="index"/> (0-based). False when it could not be opened.</summary>
    bool Open(int index);

    /// <summary>The index of the chat with the most recent activity, or -1 when no chat has any.</summary>
    int MostRecentIndex();

    /// <summary>The index of the first chat with unread messages, or -1 when none has.</summary>
    int FirstUnreadIndex();
}

/// <summary>
/// What the key layer drives in the head's shell (doc 100 sections 2 and 3): the region map the motions move, the status bar it
/// writes, the tab group <c>gt</c> steps through and the chat rail the navigation commands open. The head owns all of them; the
/// key layer never builds views of its own here.
/// </summary>
public sealed class MnemonicKeyTargets
{
    /// <summary>The Athanor editor's pane kind (doc 57 section 2).</summary>
    public const string DefaultIdePaneKind = "athanor.editor";

    public MnemonicKeyTargets(RegionMap regions, StatusBarModel statusBar)
    {
        Regions = regions ?? throw new ArgumentNullException(nameof(regions));
        StatusBar = statusBar ?? throw new ArgumentNullException(nameof(statusBar));
    }

    /// <summary>The shell's regions: <c>h</c> and <c>l</c> move between them, <c>j</c>, <c>k</c>, <c>gg</c>, <c>G</c> and Enter act inside.</summary>
    public RegionMap Regions { get; }

    /// <summary>The status bar the key layer writes on every key.</summary>
    public StatusBarModel StatusBar { get; }

    /// <summary>The control that holds the pane tab group (<c>LayoutRenderer</c>), read on each <c>gt</c>; null when the head shows no tabs.</summary>
    public Func<Control?> TabRoot { get; init; } = () => null;

    /// <summary>The GC list, used by <c>ngc1</c>, <c>topgc</c> and <c>unread</c> when the rail's selectable cannot do it alone.</summary>
    public IMnemonicChatRail? ChatRail { get; init; }

    /// <summary>The key settings in force (palette keys, which-key delay, leader).</summary>
    public MnemonicKeyOptions Keys { get; init; } = MnemonicKeyOptions.Default;

    /// <summary>
    /// The module facts the palette shows (doc 41 principle 2): each command's module, its search keywords, the commands of modules this
    /// head ships but did not load, and whether the head can run a command now.
    /// </summary>
    public MnemonicCatalog Catalog { get; init; } = MnemonicCatalog.Empty;

    /// <summary>
    /// The person's visual settings, which the theme commands (<c>Space t</c>, doc 100 section 3.2) write <c>client.theme</c> into; null
    /// when the head applies no theme from settings, and the theme commands are then not available.
    /// </summary>
    public Bazaar.Client.Settings.IClientSettings? VisualSettings { get; init; }

    /// <summary>The pane kind of the IDE that <c>wi</c> brings forward (Bazaar.Windows.md section 4): the Athanor editor (doc 57).</summary>
    public string IdePaneKind { get; init; } = DefaultIdePaneKind;

    /// <summary>The clock for the which-key delay. Tests pass a fake one.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>The region's name as the status bar shows it, in sentence case.</summary>
    public static string RegionName(FocusRegion? region) => region switch
    {
        FocusRegion.Rail => "Rail",
        FocusRegion.Chat => "Chat",
        FocusRegion.Panes => "Panes",
        _ => string.Empty,
    };
}
