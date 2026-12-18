using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Constellation;
using Bazaar.Client.Focus;
using Bazaar.Client.GitSolarSystem.Abstractions;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.GitSolarSystem.Panes;

/// <summary>
/// The Git Solar System pane body. The accessible list mirror is the working surface: Up and Down step through it, Home and
/// End jump to its ends and Enter opens the selected commit. The mnemonic keys n and p resolve through
/// <see cref="ConstellationKeymap"/>. No key here is a Ctrl chord. In the shell the list mirror is the pane's <see cref="Bazaar.Client.Focus.ISelectable"/>
/// (<see cref="ISelectableHost"/>): with the panes region active <c>j</c> and <c>k</c> step through the commits, <c>gg</c> and <c>G</c>
/// jump to the newest and the oldest, and Enter opens the selected commit (<c>git.open-commit</c>; doc 100 section 3.3.1). The solar system, drawn by Vulkan only (<see cref="GitSolarGpu"/>, with the <see cref="GitSolarCanvas"/> input layer), sits in <c>PART_Canvas</c>; a click on a commit there selects it, and the list follows.
/// </summary>
public sealed class GitSolarPaneView : UserControl, ISelectableHost
{
    // Theme tokens (one theme file drives every head). Views bind to these, never to a fixed colour or size, so a theme switch
    // restyles the pane live.
    private const string _secondaryTextToken = "color.text.secondary";

    private readonly GitSolarPaneViewModel _pane;
    private readonly TextBlock _status;
    private readonly TextBlock _empty;
    private readonly ListBox _list;
    private readonly GitSolarCanvas _canvas;
    private readonly GitSolarGpu _gpu;
    private IReadOnlyList<GitSolarListItem>? _rendered;
    private readonly CommitSelection _selection;
    private bool _rendering;

    public GitSolarPaneView(GitSolarPaneViewModel pane)
        : this(pane, null)
    {
    }

    public GitSolarPaneView(GitSolarPaneViewModel pane, ConstellationGpuOptions? gpu)
    {
        ArgumentNullException.ThrowIfNull(pane);
        _pane = pane;
        _selection = new CommitSelection(pane);

        _status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindBrush(_status, TextBlock.ForegroundProperty, _secondaryTextToken);
        ThemeBinding.BindLength(_status, "font.size.small", size => _status.FontSize = size);

        _empty = new TextBlock { Text = "No commits to show yet.", TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindBrush(_empty, TextBlock.ForegroundProperty, _secondaryTextToken);

        _list = new ListBox();
        AutomationProperties.SetName(_list, "Commits, newest first");
        _list.SelectionChanged += OnSelectionChanged;

        _canvas = new GitSolarCanvas();
        _canvas.NodeClicked += sha => _pane.Handle(GitSolarCommands.FocusCommit, sha);
        _gpu = new GitSolarGpu(_canvas, gpu) { MinHeight = 360 };
        var canvasHost = new ContentControl { Name = "PART_Canvas", Content = _gpu, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        // The graph sits right under the status line and the commit list below it with its own scroll, so thousands of commits never
        // push the graph out of view.
        _list.MaxHeight = 220;
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        ThemeBinding.BindLength(layout, "space.sm", space => layout.RowSpacing = space);
        Grid.SetRow(_status, 0);
        Grid.SetRow(_empty, 1);
        Grid.SetRow(canvasHost, 2);
        Grid.SetRow(_list, 3);
        layout.Children.Add(_status);
        layout.Children.Add(_empty);
        layout.Children.Add(canvasHost);
        layout.Children.Add(_list);
        Content = layout;

        // Tunnelling runs before the list's own key handling, so a handled key moves only the pane's selection.
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        _pane.PropertyChanged += OnPanePropertyChanged;
        Render();
    }

    /// <summary>The time-ordered commit list as the panes region drives it (doc 100 section 3.3.1).</summary>
    public Bazaar.Client.Focus.ISelectable Selection => _selection;

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The feed raises changes on its own thread, so the rebuild runs on the UI thread.
        if (Dispatcher.UIThread.CheckAccess())
        {
            Render();
        }
        else
        {
            Dispatcher.UIThread.Post(Render);
        }
    }

    /// <summary>Brings the controls in line with the view model. Rebuilds the rows only when the commit list changed, so focus stays on the list while stepping.</summary>
    private void Render()
    {
        _rendering = true;
        try
        {
            _status.Text = _pane.StatusText;

            var items = _pane.Items;
            if (!ReferenceEquals(items, _rendered))
            {
                _rendered = items;
                _list.Items.Clear();
                foreach (var item in items)
                {
                    var row = new ListBoxItem { Content = Row(item) };
                    AutomationProperties.SetName(row, item.Text);
                    _list.Items.Add(row);
                }
            }

            _empty.IsVisible = items.Count == 0;
            _list.IsVisible = items.Count > 0;
            _list.SelectedIndex = _pane.SelectedIndex;
            _canvas.Load(_pane.Scene, _pane.LatestFrame, _pane.SelectedSha, _pane.IsStale);
            _gpu.Load(_pane.Scene, _pane.LatestFrame);
            _gpu.SetSelection(_pane.SelectedSha, _pane.IsStale);
        }
        finally
        {
            _rendering = false;
        }

        _selection.RaiseChanged();
    }

    /// <summary>
    /// One commit row: the subject on its own line, then the branch, the short hash in mono and, for a comet, that it was merged from
    /// its branch, each in its own place and colour instead of one string joined with dots (doc 101 section 1.1). The row's accessible
    /// name stays the one sentence (<see cref="GitSolarListItem.Text"/>).
    /// </summary>
    private static StackPanel Row(GitSolarListItem item)
    {
        var subject = new TextBlock { Text = item.DisplaySubject, TextWrapping = TextWrapping.Wrap };
        var meta = new WrapPanel { Orientation = Orientation.Horizontal };
        void Add(TextBlock part)
        {
            ThemeBinding.BindLength(part, "space.sm", space => part.Margin = new Thickness(0, 0, space, 0));
            meta.Children.Add(part);
        }

        Add(ThemeVisuals.Caption(item.Branch));
        var sha = ThemeVisuals.Mono(item.ShortSha);
        ThemeBinding.BindBrush(sha, TextBlock.ForegroundProperty, "color.text.muted");
        ThemeBinding.BindLength(sha, "font.size.caption", size => sha.FontSize = size);
        Add(sha);
        if (item.IsComet)
        {
            Add(ThemeVisuals.Caption("Merged from its branch"));
        }

        return new StackPanel { Children = { subject, meta } };
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_rendering)
        {
            return;
        }

        _pane.SelectIndex(_list.SelectedIndex);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (HandleKey(e))
        {
            e.Handled = true;
        }
    }

    private bool HandleKey(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                _pane.MoveNext();
                return true;
            case Key.Up:
                _pane.MovePrevious();
                return true;
            case Key.Home:
                _pane.MoveFirst();
                return true;
            case Key.End:
                _pane.MoveLast();
                return true;
            case Key.Enter:
                _pane.OpenSelected();
                return true;
        }

        if (e.KeySymbol is { Length: 1 } symbol && ConstellationKeymap.TryResolve(symbol, out var command))
        {
            switch (command)
            {
                case ConstellationCommandKind.NextNeighbour:
                    _pane.MoveNext();
                    return true;
                case ConstellationCommandKind.PreviousNeighbour:
                    _pane.MovePrevious();
                    return true;
            }
        }

        return false;
    }

    // The list mirror for the region map: rows are the commits newest first, Enter opens the selected one. Changed is raised after each
    // render, on the UI thread, so the focus ring and the region map never see a feed-thread change.
    private sealed class CommitSelection(GitSolarPaneViewModel pane) : Bazaar.Client.Focus.ISelectable
    {
        public int Count => pane.Items.Count;

        public int Selected => pane.SelectedIndex;

        public event EventHandler? Changed;

        public void Select(int index) => pane.SelectIndex(index);

        public void Activate() => pane.OpenSelected();

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    }
}
