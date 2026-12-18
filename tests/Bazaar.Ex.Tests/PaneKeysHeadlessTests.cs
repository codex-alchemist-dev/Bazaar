using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Bazaar.Client.Focus;
using Bazaar.Client.Shell;
using Bazaar.Ex.Head;

namespace Bazaar.Ex.Tests;

/// <summary>
/// The pane-key seam of the root key layer (doc 100 section 3.3.1): with the panes region active and nothing pending, a key no motion,
/// reserved key or mnemonic uses goes to the panes selectable; letters, digits and keys typed while something is pending never do.
/// </summary>
public class PaneKeysHeadlessTests
{
    private sealed class KeyedList : Bazaar.Client.Focus.ISelectable, ISelectableKeys
    {
        public List<char> Keys { get; } = [];

        public int Count => 3;

        public int Selected { get; private set; } = -1;

        public event EventHandler? Changed;

        public void Select(int index)
        {
            Selected = index;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Activate()
        {
        }

        public bool TryHandleKey(char key)
        {
            if (key is not ('+' or '-')) return false;
            Keys.Add(key);
            return true;
        }
    }

    private static (Window Window, RegionMap Regions, KeyedList Pane, StatusBarModel Bar) Start()
    {
        var window = new Window { Content = new TextBlock() };
        window.Show();
        var regions = new RegionMap();
        var pane = new KeyedList();
        regions.Register(FocusRegion.Panes, pane);
        var bar = new StatusBarModel();
        var session = MnemonicSession.TryCreate(MnemonicResolver.Resolve(MnemonicHeadSetup.Combine([])), MnemonicKeyOptions.Default.PaletteKeys)!;
        _ = new MnemonicHost(window, session, new MnemonicLiveRegion(), new MnemonicKeyTargets(regions, bar));
        regions.Focus(FocusRegion.Panes);
        return (window, regions, pane, bar);
    }

    private static void Press(Window window, Key key, string symbol) => window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, symbol);

    [AvaloniaFact]
    public void Plus_and_minus_reach_the_pane_and_j_still_moves_the_selection()
    {
        var (window, _, pane, bar) = Start();

        Press(window, Key.OemPlus, "+");
        Press(window, Key.OemMinus, "-");
        Press(window, Key.J, "j");

        Assert.Equal(['+', '-'], pane.Keys);
        Assert.Equal(0, pane.Selected);
        Assert.Equal(string.Empty, bar.Notice);
        window.Close();
    }

    [AvaloniaFact]
    public void A_pending_count_keeps_the_key_with_the_router()
    {
        var (window, _, pane, _) = Start();

        Press(window, Key.D3, "3");
        Press(window, Key.OemPlus, "+");

        Assert.Empty(pane.Keys);
        window.Close();
    }

    [AvaloniaFact]
    public void Outside_the_panes_region_the_pane_gets_no_keys()
    {
        var (window, regions, pane, _) = Start();
        regions.Focus(FocusRegion.Chat);

        Press(window, Key.OemPlus, "+");

        Assert.Empty(pane.Keys);
        window.Close();
    }
}
