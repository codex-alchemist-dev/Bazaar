using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Icons;
using Bazaar.Client.Motion.Avalonia;
using ISelectable = Bazaar.Client.Focus.ISelectable;
using ISelectableHost = Bazaar.Client.Focus.ISelectableHost;

namespace Bazaar.Client.Vault;

/// <summary>
/// Draws a <see cref="VaultSearchPaneViewModel"/> as a list plus detail (doc 18; doc 100 section 4, doc 101 section 1.1). The list
/// column holds the query box (a sunken well) and the results: per note its title, its path in mono and a snippet with the query's
/// words marked. With no query it shows the notes opened in this pane; with no results it says so and what to try. The detail holds
/// the opened note: its title, its facts, and its text at the reading measure with <c>[[wiki-links]]</c> drawn as links. Pressing a
/// result loads its body. Head-neutral: it uses only Avalonia controls, so Windows and Android share it.
/// </summary>
public sealed class VaultSearchView : UserControl, ISelectableHost
{
    /// <summary>Below this width the opened note replaces the list (Esc returns).</summary>
    public const double NarrowWidth = ListDetail.NarrowWidth;

    // How many opened notes the empty query lists.
    private const int _recentLimit = 8;

    private readonly VaultSearchPaneViewModel _pane;
    private readonly TextBox _query;
    private readonly TextBlock _status;
    private readonly TextBlock _lexical;
    private readonly StackPanel _results;
    private readonly StackPanel _recentPanel;
    private readonly StackPanel _noResults;
    private readonly StackPanel _detailHead;
    private readonly TextBlock _opened;
    private readonly StackPanel _detailHint;
    private readonly ListDetail _layout;
    private readonly RowSelection _selection;
    private readonly List<VaultCardDto> _recent = [];
    private readonly List<VaultCardDto> _rows = [];

    public VaultSearchView(VaultSearchPaneViewModel pane)
    {
        _pane = pane ?? throw new ArgumentNullException(nameof(pane));
        _pane.Changed += (_, _) =>
        {
            if (Dispatcher.UIThread.CheckAccess()) Redraw();
            else Dispatcher.UIThread.Post(Redraw);
        };

        _query = PaneBlocks.SearchBox("Search the Vault", "Search the Vault");
        _query.Name = "QueryBox";
        _query.Text = pane.Query;
        _query.TextChanged += (_, _) => _pane.Query = _query.Text ?? string.Empty;
        _query.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                _ = _pane.SearchAsync(CancellationToken.None);
                e.Handled = true;
            }
        };

        var search = ThemeVisuals.Secondary(new Button { Content = "Search", Name = "SearchButton" });
        AutomationProperties.SetName(search, "Run Vault search");
        search.Click += (_, _) => _ = _pane.SearchAsync(CancellationToken.None);
        DockPanel.SetDock(search, Dock.Right);
        var queryLine = new DockPanel { Children = { search, _query } };
        ThemeBinding.BindLength(search, "space.sm", x => search.Margin = new Thickness(x, 0, 0, 0));

        _status = ThemeVisuals.Caption(string.Empty);
        _status.Name = "StatusText";
        _lexical = ThemeVisuals.Caption("Text match only: this server has no embedding profile.");
        var header = new StackPanel { Children = { ThemeVisuals.Heading("Vault"), queryLine, _status, _lexical } };
        ThemeBinding.BindLength(header, "space.sm", x => header.Spacing = x);

        _results = new StackPanel { Name = "ResultsPanel" };
        _recentPanel = new StackPanel { Name = "RecentPanel" };
        _noResults = new StackPanel { Name = "NoResults" };
        ThemeBinding.BindLength(_noResults, "space.sm", x => _noResults.Spacing = x);
        ThemeBinding.BindLength(_noResults, "space.md", x => _noResults.Margin = new Thickness(x, x / 2));
        var list = new StackPanel { Children = { _noResults, _recentPanel, _results } };

        _detailHead = new StackPanel();
        ThemeBinding.BindLength(_detailHead, "space.lg", x => _detailHead.Spacing = x);
        _opened = ThemeVisuals.Body(string.Empty);
        _opened.Name = "OpenedBody";
        _opened.IsVisible = false;
        _detailHint = new StackPanel();
        var detail = new StackPanel { Children = { _detailHint, _detailHead, _opened } };
        ThemeBinding.BindLength(detail, "space.lg", x => detail.Spacing = x);

        _layout = new ListDetail(header, list, detail, "Back to results");
        _selection = new RowSelection(() => _rows.Count, SelectedIndex, i => _ = _pane.OpenAsync(_rows[i], CancellationToken.None), _layout.OpenDetail);
        Content = _layout;
        Redraw();
    }

    /// <summary>
    /// The result list (or, with no query, the opened notes) for the panes region (doc 100 section 3.3): <c>j</c>/<c>k</c> open the
    /// next or previous note in the detail, <c>Enter</c> shows the detail (in the narrow layout it replaces the list). The shell's panes
    /// region finds it through <see cref="ISelectableHost"/> while this pane is the shown one.
    /// </summary>
    public ISelectable Selection => _selection;

    /// <summary>True when the narrow layout shows the opened note instead of the list.</summary>
    public bool ShowsDetail => _layout.ShowsDetail;

    /// <summary>Back to the list in the narrow layout, as Esc does inside the pane. Returns false when the list already shows.</summary>
    public bool ShowList() => _layout.ShowList();

    /// <summary>The spoken name of a result row: "Open" and its title, kept within the 120-character name limit.</summary>
    private static string OpenButtonName(string? title)
    {
        const int maxLength = 120;
        string name = $"Open {title}".Trim();
        return name.Length <= maxLength ? name : name[..maxLength].TrimEnd();
    }

    private static bool Same(VaultCardDto a, VaultCardDto b) => a.DocId == b.DocId && a.Ordinal == b.Ordinal;

    private int SelectedIndex() => _pane.OpenedCard is { } open ? _rows.FindIndex(c => Same(c, open)) : -1;

    private void Redraw()
    {
        if (_pane.OpenedCard is { } opened && _pane.OpenedBody is not null && !_pane.OpenFailed)
        {
            _recent.RemoveAll(c => Same(c, opened));
            _recent.Insert(0, opened);
            if (_recent.Count > _recentLimit) _recent.RemoveRange(_recentLimit, _recent.Count - _recentLimit);
        }

        // The words of the search the results answer, not whatever the box holds now.
        var asked = _pane.SearchedText;
        var terms = VaultText.Terms(asked);
        var results = _pane.Results;
        var idle = results.Count == 0 && asked.Length == 0;
        var empty = results.Count == 0 && asked.Length > 0 && _pane.StatusMessage is not null;

        _status.Text = _pane.StatusMessage;
        _status.IsVisible = _pane.StatusMessage is not null && !empty && !idle;
        _lexical.IsVisible = results.Count > 0 && _pane.LexicalOnly;

        _noResults.Children.Clear();
        _noResults.IsVisible = empty;
        if (empty)
        {
            var noMatch = _pane.StatusMessage!.StartsWith("No matches", StringComparison.Ordinal);
            _noResults.Children.Add(ThemeVisuals.Body(noMatch ? $"No notes you can read match “{asked}”." : _pane.StatusMessage!));
            if (noMatch) _noResults.Children.Add(ThemeVisuals.Muted("Try fewer words, another word for the same idea, or a project's name."));
        }

        _rows.Clear();
        _rows.AddRange(results.Count > 0 ? results : idle ? _recent : []);

        _recentPanel.Children.Clear();
        _recentPanel.IsVisible = idle;
        if (idle)
        {
            if (_recent.Count == 0)
            {
                _recentPanel.Children.Add(Inset(ThemeVisuals.Muted("Notes you open appear here.", small: true)));
            }
            else
            {
                _recentPanel.Children.Add(Inset(PaneBlocks.HeadingWithCount("Recently opened", _recent.Count, small: true)));
                foreach (var card in _recent) _recentPanel.Children.Add(Row(card, []));
            }
        }

        _results.Children.Clear();
        foreach (var card in results) _results.Children.Add(Row(card, terms));

        DrawDetail(idle);
        _selection.Raise();
    }

    private Button Row(VaultCardDto card, IReadOnlyList<string> terms)
    {
        // ListRow's secondary line is secondary text; the path is a machine value (mono, muted; doc 101 section 1.1), so it and the
        // snippet are added under the title instead.
        var row = ThemeVisuals.ListRow(card.Title, null, PaneBlocks.Icon(TypeIcon(card.Type)));
        if (row.TitleText.Parent is StackPanel texts)
        {
            texts.Children.Add(PaneBlocks.MonoCaption(card.Path));
            if (card.Gist.Length > 0) texts.Children.Add(Snippet(card.Gist, terms));
            ThemeBinding.BindLength(texts, "space.sm", x => texts.Margin = new Thickness(0, x / 2));
        }

        row.IsSelected = _pane.OpenedCard is { } open && Same(open, card);
        var button = PaneBlocks.RowButton(row, null, OpenButtonName(card.Title));
        button.Click += (_, _) =>
        {
            _layout.OpenDetail();
            _ = _pane.OpenAsync(card, CancellationToken.None);
        };
        return button;
    }

    // The snippet: two lines at most in the small size, secondary text, the query's words marked.
    private static TextBlock Snippet(string gist, IReadOnlyList<string> terms)
    {
        var snippet = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        snippet.Classes.Add("snippet");
        ThemeBinding.BindLength(snippet, "font.size.small", x => snippet.FontSize = x);
        ThemeBinding.BindBrush(snippet, TextBlock.ForegroundProperty, "color.text.secondary");
        ThemeBinding.BindLength(snippet, "space.xs", x => snippet.Margin = new Thickness(0, x / 2, 0, 0));
        VaultText.Fill(snippet, gist, terms, fragment: true);
        return snippet;
    }

    private void DrawDetail(bool idle)
    {
        _detailHint.Children.Clear();
        _detailHead.Children.Clear();
        var card = _pane.OpenedCard;
        var body = _pane.OpenedBody;
        _opened.IsVisible = body is not null;
        if (card is null || body is null)
        {
            _opened.Text = body;
            _detailHint.Children.Add(idle || _rows.Count == 0
                ? ThemeVisuals.EmptyState("The Vault holds what the company writes down: notes, decisions and agent memory. Search it by meaning or by words.", "Enter", "search")
                : ThemeVisuals.EmptyState("Pick a note to read it here.", "j", "move down the results"));
            return;
        }

        _detailHead.Children.Add(ThemeVisuals.Title(card.Title));
        if (_pane.OpenFailed)
        {
            // The open failed: say what happened, without facts that suggest the note was read.
            _opened.Inlines = null;
            _opened.Text = null;
            _opened.IsVisible = false;
            _detailHead.Children.Add(PaneBlocks.Notice(body + " Try again, or pick another note.", "OpenError"));
            return;
        }

        var facts = new List<(string, Control)> { ("Path", Selectable(card.Path)) };
        if (card.HeadingPath.Length > 0) facts.Add(("Section", ThemeVisuals.Body(string.Join(" / ", card.HeadingPath))));
        if (card.Project is { Length: > 0 } project) facts.Add(("Project", ThemeVisuals.Body(project)));
        if (card.Type.Length > 0) facts.Add(("Type", ThemeVisuals.Body(PaneBlocks.Sentence(card.Type.Replace('-', ' ')))));
        facts.Add(("Matched by", ThemeVisuals.Body(BasisText(card.Basis))));
        _detailHead.Children.Add(PaneBlocks.Facts([.. facts]));

        // Plain text keeps Text readable for tests and assistive tech; links and marks need inlines.
        if (VaultText.HasWikiLinks(body))
        {
            VaultText.Fill(_opened, body, []);
        }
        else
        {
            _opened.Inlines = null;
            _opened.Text = body;
        }
    }

    // A glyph for the kind of note, so a decision, an incident and an agent's memory read apart at a glance.
    // The types are doc 18's front-matter types (memory has sub-types such as memory-working).
    private static IconKind TypeIcon(string type) => type switch
    {
        "decision" => IconKind.Check,
        "plan" => IconKind.Roadmap,
        "draft" => IconKind.Edit,
        "archive" => IconKind.Archive,
        "twin" => IconKind.Agent,
        _ when type.StartsWith("memory", StringComparison.Ordinal) => IconKind.Agent,
        _ => IconKind.Vault,
    };

    // Why the server returned the note (doc 18): literal evidence, or a similarity match only.
    private static string BasisText(string basis) => basis switch
    {
        "Extracted" => "Its words or a link to it",
        "Inferred" => "Similar meaning",
        _ => PaneBlocks.Sentence(basis),
    };

    private static SelectableTextBlock Selectable(string text)
    {
        var value = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        value.Bind(TextBlock.FontFamilyProperty, value.GetResourceObservable("Bazaar.font.family.mono"));
        ThemeBinding.BindLength(value, "font.size.mono", x => value.FontSize = x);
        ThemeBinding.BindBrush(value, TextBlock.ForegroundProperty, "color.text.primary");
        return value;
    }

    // Lines up a label with the row text and gives it a large space above.
    private static Border Inset(Control child)
    {
        var border = new Border { Child = child };
        double side = 0, top = 0;
        void Pad() => border.Padding = new Thickness(side, top, side, top / 4);
        ThemeBinding.BindLength(border, "space.md", x => { side = x; Pad(); });
        ThemeBinding.BindLength(border, "space.sm", x => { top = x; Pad(); });
        return border;
    }
}
