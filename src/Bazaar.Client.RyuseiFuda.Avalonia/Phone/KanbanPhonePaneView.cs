using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.RyuseiFuda.Workday;

namespace Bazaar.Client.RyuseiFuda.Phone;

/// <summary>
/// Builds the phone body of <see cref="KanbanPhonePaneViewModel"/>: the status line, then the five columns one under another.
/// Each card has one button per other column; a press calls the view model's revision-checked move. The body redraws on
/// the view model's <see cref="KanbanPhonePaneViewModel.Changed"/> event, so a conflict or a refusal shows at once. Phone type and
/// targets only (doc 101 section 6.1): headings 18, body 15 on a 22 line, small 12, and every move button at least 48 dp.
/// </summary>
public static class KanbanPhonePaneView
{
    /// <summary>The pane body, scrollable so a long board fits a phone-height page.</summary>
    public static ScrollViewer Create(KanbanPhonePaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);

        var body = new StackPanel();
        ThemeBinding.BindLength(body, "space.lg", gap => body.Spacing = gap);
        ThemeBinding.BindLength(body, "space.md", pad => body.Margin = new Thickness(pad));
        var scroll = new ScrollViewer { Content = body };
        ThemeBinding.BindBrush(scroll, TemplatedControl.BackgroundProperty, "color.background.base");

        void Render()
        {
            body.Children.Clear();
            if (pane.Status is { } status)
            {
                var line = ThemeVisuals.PhoneBody(status);
                line.FontWeight = FontWeight.SemiBold;
                line.Name = "BoardStatus";
                body.Children.Add(line);
            }

            foreach (var column in pane.Columns)
            {
                body.Children.Add(ColumnView(pane, column));
            }
        }

        pane.Changed += (_, _) => Render();
        Render();
        return scroll;
    }

    private static StackPanel ColumnView(KanbanPhonePaneViewModel pane, KanbanPhoneColumn column)
    {
        var stack = new StackPanel();
        ThemeBinding.BindLength(stack, "space.sm", gap => stack.Spacing = gap);
        var title = ThemeVisuals.PhoneHeading($"{column.Title} ({column.Cards.Count})");
        title.Classes.Add("column-title");
        stack.Children.Add(title);

        if (column.Cards.Count == 0)
        {
            stack.Children.Add(ThemeVisuals.PhoneSmall("No cards"));
        }

        foreach (var card in column.Cards)
        {
            stack.Children.Add(CardView(pane, card));
        }

        return stack;
    }

    private static Border CardView(KanbanPhonePaneViewModel pane, KanbanPhoneCard card)
    {
        var content = new StackPanel();
        ThemeBinding.BindLength(content, "space.sm", gap => content.Spacing = gap);
        var title = ThemeVisuals.PhoneBody(card.Title);
        title.FontWeight = FontWeight.Medium;
        content.Children.Add(title);

        if (card.Blocked)
        {
            content.Children.Add(ThemeVisuals.PhoneStatePill("Blocked", PillState.Failing));
        }

        if (card.BlockerTitles.Count > 0)
        {
            content.Children.Add(ThemeVisuals.PhoneSmall($"Blocked by {string.Join(", ", card.BlockerTitles)}"));
        }

        var moves = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var target in KanbanStates.All.Where(state => state != card.State))
        {
            var targetTitle = KanbanStates.TitleOf(target);
            var button = ThemeVisuals.PhoneSecondary(new Button { Content = $"To {targetTitle}", IsEnabled = !pane.IsBusy });
            ThemeBinding.BindLength(button, "space.sm", gap => button.Margin = new Thickness(0, 0, gap, gap));
            AutomationProperties.SetName(button, $"Move {card.Title} to {targetTitle}");
            button.Click += (_, _) => _ = pane.MoveAsync(card.Id, target);
            moves.Children.Add(button);
        }

        content.Children.Add(moves);

        var border = ThemeVisuals.RaisedCard(content);
        AutomationProperties.SetName(border, card.Blocked ? $"{card.Title}, blocked" : card.Title);
        return border;
    }
}
