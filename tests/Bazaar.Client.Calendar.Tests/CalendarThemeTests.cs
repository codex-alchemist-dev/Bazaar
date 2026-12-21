using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Bazaar.Client.Calendar.Panes;
using Bazaar.Client.Icons;
using Bazaar.Client.Icons.Avalonia;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;

namespace Bazaar.Client.Calendar.Tests;

/// <summary>The calendar month grid takes every colour from the theme (doc 101 sections 1.1 and 6) and renders in the bundled themes.</summary>
public class CalendarThemeTests
{
    private const string _model = """
        {"displayTimezone":"viewer","events":[
          {"id":"a","kind":"vacation","title":"Sam away","startsAt":"2026-11-10","endsAt":"2026-11-11","allDay":true,"tz":"UTC","agentId":null,"projectId":null,"affectsAvailability":true,"status":"confirmed"},
          {"id":"b","kind":"release","title":"Ship 0.2","startsAt":"2026-11-20T09:00:00Z","endsAt":"2026-11-20T10:00:00Z","allDay":false,"tz":"UTC","agentId":null,"projectId":null,"affectsAvailability":false,"status":"cancelled"},
          {"id":"c","kind":"planning","title":"Sprint review","startsAt":"2026-11-18T15:00:00Z","endsAt":"2026-11-18T16:00:00Z","allDay":false,"tz":"UTC","agentId":null,"projectId":null,"affectsAvailability":false,"status":"confirmed"}
        ]}
        """;

    private static Control View()
    {
        var registry = PaneRegistry.Compose([new CalendarPaneModule(CalendarTestSupport.Mapper(TimeZoneInfo.Utc))]);
        return registry.CreateView(registry.Create(CalendarTestSupport.Descriptor(_model)));
    }

    private static IBrush Token(string token) => (IBrush)Application.Current!.FindResource("Bazaar.brush." + token)!;

    [AvaloniaFact]
    public void Month_steps_are_icon_buttons_with_names()
    {
        ThemedFrames.Apply("void");
        var view = View();
        var window = new Window { Content = view, Width = 900, Height = 700 };
        window.Show();

        var previous = view.GetLogicalDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Previous month");
        var next = view.GetLogicalDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Next month");
        Assert.Equal(IconKind.ChevronLeft, Assert.IsType<BazaarIcon>(previous.Content).Kind);
        Assert.Equal(IconKind.ChevronRight, Assert.IsType<BazaarIcon>(next.Content).Kind);
        window.Close();
    }

    [AvaloniaFact]
    public void Today_is_outlined_in_the_accent_and_other_days_sit_on_a_hairline()
    {
        ThemedFrames.Apply("void");
        var view = View();
        var window = new Window { Content = view, Width = 900, Height = 700 };
        window.Show();

        var cells = view.GetLogicalDescendants().OfType<Border>().Where(b => b.Child is StackPanel { Children: [TextBlock, ..] } && b.MinHeight > 0).ToList();
        var today = Assert.Single(cells, c => c.BorderThickness.Left == 2);
        Assert.Equal("18", ((TextBlock)((StackPanel)today.Child!).Children[0]).Text);
        Assert.Same(Token("color.accent.default"), today.BorderBrush);
        Assert.All(cells.Where(c => c != today), c => Assert.Same(Token("color.border.subtle"), c.BorderBrush));

        ThemedFrames.Apply("paper");
        Assert.Same(Token("color.accent.default"), today.BorderBrush);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void Calendar_renders_in_the_bundled_themes(string theme)
    {
        ThemedFrames.Apply(theme);
        ThemedFrames.Save(ThemedFrames.Pane("Company calendar", View()), $"calendar-{theme}", 900, 700);
    }
}
