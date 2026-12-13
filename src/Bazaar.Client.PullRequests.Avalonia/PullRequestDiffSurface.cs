using Avalonia;
using Avalonia.Controls;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.PullRequests;

/// <summary>
/// The native diff hunk surface (doc 21, Client review and merge: Android has no Monaco, so the diff is drawn natively). It is a
/// plain stack of monospace lines: a muted header per hunk, then the lines. Added and removed lines carry a bar down their left
/// edge in the health pair colour (doc 101 section 6); the line's own +/- stays the first character, so colour is never the only
/// cue. Context is unmarked. Every colour, the mono family and the spacing come from theme tokens. Read only.
/// </summary>
public sealed class PullRequestDiffSurface : ScrollViewer
{
    private const string _addedToken = "color.health.healthy.background";
    private const string _removedToken = "color.health.failing.background";
    private const string _headerToken = "color.text.muted";

    // The same 3 px bar the theme draws on a selected list row, so a changed line reads as marked, not as a different surface.
    private static readonly Thickness _bar = new(3, 0, 0, 0);

    private readonly StackPanel _lines = new() { Spacing = 0 };

    public PullRequestDiffSurface()
    {
        Name = "DiffSurface";
        Content = _lines;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
    }

    /// <summary>Number of lines drawn, for tests and for the host's status.</summary>
    public int LineCount => _lines.Children.Count;

    /// <summary>Replaces the drawn lines.</summary>
    public void Render(IEnumerable<DiffLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        _lines.Children.Clear();
        foreach (var line in lines)
        {
            _lines.Children.Add(Line(line));
        }
    }

    private static Border Line(DiffLine line)
    {
        var text = new TextBlock { Text = line.Text };
        text.Bind(TextBlock.FontFamilyProperty, text.GetResourceObservable("Bazaar.font.family.mono"));
        ThemeBinding.BindLength(text, "font.size.mono", size => text.FontSize = size);
        if (line.Kind == DiffLineKind.Header)
        {
            ThemeBinding.BindBrush(text, TextBlock.ForegroundProperty, _headerToken);
        }

        var row = new Border { Child = text, BorderThickness = _bar, Name = "DiffLine_" + line.Kind };
        ThemeBinding.BindLength(row, "space.sm", space => row.Padding = new Thickness(space, 0, 0, 0));
        if (Bar(line.Kind) is { } token)
        {
            ThemeBinding.BindBrush(row, Border.BorderBrushProperty, token);
        }

        return row;
    }

    private static string? Bar(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Added => _addedToken,
        DiffLineKind.Removed => _removedToken,
        _ => null,
    };
}
