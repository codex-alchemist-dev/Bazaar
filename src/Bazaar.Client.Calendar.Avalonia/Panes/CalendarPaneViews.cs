using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Icons;
using Bazaar.Client.Icons.Avalonia;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Calendar.Panes;

/// <summary>
/// The month-grid body of the calendar pane. Colours, sizes and spacing come from theme tokens, never fixed values (doc 101
/// section 1.1): the days sit on hairline cells, today is outlined in the accent, days outside the month and cancelled entries
/// are muted, and each entry is a small raised chip.
/// </summary>
internal static class CalendarPaneViews
{
    // A day cell holds its number and about three one-line chips before it grows (doc 100 section 4 row rhythm).
    private const double _dayMinHeight = 72;
    private static readonly string[] _weekdays = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    internal static StackPanel Calendar(CalendarPaneViewModel calendar)
    {
        var root = Stack("space.md");

        void Render()
        {
            root.Children.Clear();
            root.Children.Add(Header(calendar, Render));
            var grid = Stack("space.xs");
            grid.Children.Add(WeekdayRow());
            foreach (var week in calendar.BuildWeeks())
            {
                grid.Children.Add(WeekRow(week));
            }

            root.Children.Add(grid);
        }

        Render();
        return root;
    }

    // The month as the heading on the left; Today and the month steps together on the right.
    private static Grid Header(CalendarPaneViewModel calendar, Action render)
    {
        var month = new TextBlock { Text = calendar.MonthLabel, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(month, "font.size.heading", size => month.FontSize = size);
        var today = new Button { Content = "Today", VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(today, "Go to today");
        today.Click += (_, _) => { calendar.GoToToday(); render(); };
        var steps = Stack("space.xs", Orientation.Horizontal);
        steps.Children.Add(today);
        steps.Children.Add(IconButton("Previous month", IconKind.ChevronLeft, () => { calendar.PreviousMonth(); render(); }));
        steps.Children.Add(IconButton("Next month", IconKind.ChevronRight, () => { calendar.NextMonth(); render(); }));
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(steps, 1);
        header.Children.Add(month);
        header.Children.Add(steps);
        return header;
    }

    private static Button IconButton(string name, IconKind kind, Action action)
    {
        var button = new Button
        {
            Content = new BazaarIcon { Kind = kind, IsDecorative = true },
            Classes = { "subtle" },
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    private static Grid WeekdayRow()
    {
        var grid = SevenColumns();
        for (var i = 0; i < 7; i++)
        {
            var label = new TextBlock { Text = _weekdays[i] };
            ThemeBinding.BindLength(label, "font.size.caption", size => label.FontSize = size);
            ThemeBinding.BindBrush(label, TextBlock.ForegroundProperty, "color.text.muted");
            ThemeBinding.BindLength(label, "space.sm", space => label.Margin = new Thickness(space, 0));
            Grid.SetColumn(label, i);
            grid.Children.Add(label);
        }

        return grid;
    }

    private static Grid WeekRow(IReadOnlyList<CalendarDayCell> week)
    {
        var grid = SevenColumns();
        for (var i = 0; i < week.Count; i++)
        {
            var cell = DayCell(week[i]);
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }

        return grid;
    }

    private static Grid SevenColumns()
    {
        var grid = new Grid();
        for (var i = 0; i < 7; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        }

        return grid;
    }

    private static Border DayCell(CalendarDayCell day)
    {
        var stack = Stack("space.xs");
        var number = new TextBlock
        {
            Text = day.Date.Day.ToString(CultureInfo.InvariantCulture),
            FontWeight = day.IsToday ? FontWeight.SemiBold : FontWeight.Normal,
        };
        ThemeBinding.BindLength(number, "font.size.small", size => number.FontSize = size);
        if (day.IsToday)
        {
            ThemeBinding.BindBrush(number, TextBlock.ForegroundProperty, "color.text.accent");
        }
        else if (!day.InVisibleMonth)
        {
            ThemeBinding.BindBrush(number, TextBlock.ForegroundProperty, "color.text.muted");
        }

        stack.Children.Add(number);
        foreach (var chip in day.Chips)
        {
            stack.Children.Add(Chip(chip));
        }

        // Today keeps its two-pixel outline, now in the accent; every other day sits on a hairline. Days outside the month
        // recede through their muted number alone: a sunken fill reads as a heavy block on the dark themes.
        var border = new Border
        {
            Margin = new Thickness(1),
            MinHeight = _dayMinHeight,
            BorderThickness = new Thickness(day.IsToday ? 2 : 1),
            Child = stack,
        };
        ThemeBinding.BindBrush(border, Border.BorderBrushProperty, day.IsToday ? "color.accent.default" : "color.border.subtle");
        ThemeBinding.BindRadius(border, "radius.sm");
        ThemeBinding.BindLength(border, "space.xs", pad => border.Padding = new Thickness(pad));
        return border;
    }

    private static Border Chip(CalendarChip chip)
    {
        var text = new TextBlock { Text = chip.Label, TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindLength(text, "font.size.caption", size => text.FontSize = size);
        if (chip.IsCancelled)
        {
            text.TextDecorations = TextDecorations.Strikethrough;
            ThemeBinding.BindBrush(text, TextBlock.ForegroundProperty, "color.text.muted");
        }

        var border = new Border { BorderThickness = new Thickness(1), Child = text };
        ThemeBinding.BindBrush(border, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(border, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(border, "radius.sm");
        ThemeBinding.BindPadding(border, "space.xs", "space.xs");
        AutomationProperties.SetName(border, chip.AccessibleName);
        return border;
    }

    private static StackPanel Stack(string spacingToken, Orientation orientation = Orientation.Vertical)
    {
        var stack = new StackPanel { Orientation = orientation };
        ThemeBinding.BindLength(stack, spacingToken, space => stack.Spacing = space);
        return stack;
    }
}
