using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Bazaar.Client.IssueFiler;

/// <summary>
/// The Issue Filer Holds pane body (docs/design/70 section 12): one card per hold with the exact redacted draft and the facts about why it
/// waits. Nothing is focused by default and Approve is never the default action: Reject comes first, and Approve is a plain button with the
/// same weight. State is always in words (the reason, the outcome note), never colour alone. No Ctrl chords.
/// </summary>
public static class IssueFilerPaneView
{
    public static Control Create(IssueFilerPaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);

        var content = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        var root = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        void Rebuild()
        {
            content.Children.Clear();
            content.Children.Add(Action("Refresh", "RefreshButton", "Refresh issue holds", () => pane.RefreshAsync()));
            content.Children.Add(Text(pane.StatusText, "HoldsStatus"));
            if (pane.Note.Length > 0)
            {
                content.Children.Add(Text(pane.Note, "HoldsNote", secondary: true));
            }

            if (pane.State != IssueFilerPaneState.Available)
            {
                return;
            }

            var list = new StackPanel { Spacing = 10, Name = "HoldList" };
            foreach (var hold in pane.Holds)
            {
                list.Children.Add(Card(pane, hold));
            }

            content.Children.Add(list);
        }

        void OnChanged(object? sender, EventArgs e)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                Rebuild();
            }
            else
            {
                Dispatcher.UIThread.Post(Rebuild);
            }
        }

        Rebuild();
        root.AttachedToVisualTree += async (_, _) =>
        {
            pane.Changed += OnChanged;
            if (pane.State == IssueFilerPaneState.NotLoaded)
            {
                await pane.RefreshAsync();
            }
        };
        root.DetachedFromVisualTree += (_, _) => pane.Changed -= OnChanged;
        return root;
    }

    /// <summary>The words a screen reader gets for one hold: every fact the card shows, in one line.</summary>
    internal static string Describe(HoldInfo hold) =>
        $"Hold: {hold.Title}. Signal kind {hold.SignalKind}. Scope {hold.ScopeKind} {hold.ScopeId}. Waiting because {hold.Reason}. " +
        $"Labels {(hold.Labels.Count == 0 ? "none" : string.Join(", ", hold.Labels))}. Created {Stamp(hold.CreatedAt)}. Expires {Stamp(hold.ExpiresAt)}.";

    private static string Stamp(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    private static Border Card(IssueFilerPaneViewModel pane, HoldInfo hold)
    {
        var id = hold.HoldId.ToString("N");
        var box = new StackPanel { Spacing = 4 };
        box.Children.Add(new TextBlock { Text = hold.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Name = $"HoldTitle_{id}" });
        box.Children.Add(Line($"Signal kind: {hold.SignalKind}", $"HoldKind_{id}"));
        box.Children.Add(Line($"Scope: {hold.ScopeKind} {hold.ScopeId}", $"HoldScope_{id}"));
        box.Children.Add(Line($"Waiting because: {hold.Reason}", $"HoldReason_{id}"));
        box.Children.Add(Line($"Labels: {(hold.Labels.Count == 0 ? "none" : string.Join(", ", hold.Labels))}", $"HoldLabels_{id}"));
        box.Children.Add(Line($"Created: {Stamp(hold.CreatedAt)}", $"HoldCreated_{id}"));
        box.Children.Add(Line($"Expires: {Stamp(hold.ExpiresAt)}", $"HoldExpires_{id}"));
        box.Children.Add(Line("Exact text that would be filed:", $"HoldBodyLabel_{id}"));
        box.Children.Add(new TextBlock { Text = hold.Body, TextWrapping = TextWrapping.Wrap, Name = $"HoldBody_{id}", Margin = new Thickness(12, 0, 0, 0) });

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Action("Reject", $"Reject_{id}", $"Reject {hold.Title}; nothing is sent", () => pane.RejectAsync(hold)));
        buttons.Children.Add(Action("Approve", $"Approve_{id}", $"Approve {hold.Title}; files the exact text shown", () => pane.ApproveAsync(hold)));
        box.Children.Add(buttons);

        var card = new Border { Child = box, BorderThickness = new Thickness(1), Padding = new Thickness(10), Name = $"Hold_{id}" };
        AutomationProperties.SetName(card, Describe(hold));
        return card;
    }

    private static TextBlock Line(string text, string name)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Name = name };
        if (Secondary() is { } brush)
        {
            block.Foreground = brush;
        }

        return block;
    }

    private static TextBlock Text(string text, string name, bool secondary = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Name = name };
        if (secondary && Secondary() is { } brush)
        {
            block.Foreground = brush;
        }

        AutomationProperties.SetName(block, text);
        return block;
    }

    private static Button Action(string text, string name, string accessible, Func<Task> run)
    {
        var button = new Button { Content = text, Name = name, Margin = new Thickness(0, 0, 8, 0), Focusable = true };
        AutomationProperties.SetName(button, accessible);
        button.Click += async (_, _) => await run();
        return button;
    }

    private static IBrush? Secondary()
    {
        var app = Application.Current;
        return app is not null && app.TryGetResource("Bazaar.brush.color.text.secondary", app.ActualThemeVariant, out var v) && v is IBrush b ? b : null;
    }
}
