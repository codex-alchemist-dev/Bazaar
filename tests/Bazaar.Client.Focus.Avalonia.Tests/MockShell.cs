using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Bazaar.Client.Focus.Avalonia.Tests;

/// <summary>A three-column stand-in for the desktop shell (doc 100 section 2): rail list, chat, pane area, on Void colours.</summary>
internal sealed class MockShell
{
    public static readonly Color Background = Color.Parse("#000000");
    public static readonly Color Surface = Color.Parse("#0B0D12");
    public static readonly Color Hairline = Color.Parse("#262B36");
    public static readonly Color Accent = Color.Parse("#A1BCFF");
    public static readonly Color TextPrimary = Color.Parse("#F3F5F9");
    public static readonly Color TextSecondary = Color.Parse("#A7AEBB");

    public MockShell(int railRows = 6)
    {
        Rail = new ListBox
        {
            ItemsSource = Enumerable.Range(1, railRows).Select(i => $"Chat {i}").ToArray(),
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(TextPrimary),
        };
        RailRegion = Column(new DockPanel
        {
            Children =
            {
                Heading("Chats"),
                Rail,
            },
        });
        DockPanel.SetDock(((DockPanel)RailRegion.Child!).Children[0], Dock.Top);

        ChatRegion = Column(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Heading("Workday"),
                Line("Mira", "Pushed the board fix; CI is green."),
                Line("Charles", "Reviewing the rail rows next."),
                Line("You", "Thanks, merging after the screenshots."),
            },
        });
        PanesRegion = Column(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Heading("Dashboard   Board   Vault"),
                Line("Needs you", "2 approvals, 1 card in Review"),
                Line("Build", "main green, 4 min ago"),
            },
        });

        FocusRing.SetRegion(RailRegion, FocusRegion.Rail);
        FocusRing.SetRegion(ChatRegion, FocusRegion.Chat);
        FocusRing.SetRegion(PanesRegion, FocusRegion.Panes);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("260,*,420"),
            Margin = new Thickness(8),
        };
        Grid.SetColumn(RailRegion, 0);
        Grid.SetColumn(ChatRegion, 1);
        Grid.SetColumn(PanesRegion, 2);
        grid.Children.Add(RailRegion);
        grid.Children.Add(ChatRegion);
        grid.Children.Add(PanesRegion);

        Window = new Window
        {
            Width = 1200,
            Height = 600,
            Background = new SolidColorBrush(Background),
            RequestedThemeVariant = ThemeVariant.Dark,
            Content = grid,
        };
    }

    public Window Window { get; }

    public ListBox Rail { get; }

    public Border RailRegion { get; }

    public Border ChatRegion { get; }

    public Border PanesRegion { get; }

    /// <summary>Puts the Void tokens the ring reads into <paramref name="resources"/> under their theme keys.</summary>
    public static void AddTokens(IResourceDictionary resources, bool withRingColour = false)
    {
        resources["Bazaar.brush.color.accent.default"] = new SolidColorBrush(Accent);
        resources["Bazaar.brush.color.border.default"] = new SolidColorBrush(Hairline);
        resources["Bazaar.brush.color.background.base"] = new SolidColorBrush(Background);
        resources["Bazaar.brush.color.background.surface"] = new SolidColorBrush(Surface);
        resources["Bazaar.radius.md"] = 10.0;
        resources["Bazaar.focus.ring.width"] = 2.0;
        if (withRingColour) resources["Bazaar.brush.color.focus.ring"] = new SolidColorBrush(Accent);
    }

    private static Border Column(Control child) => new()
    {
        Background = new SolidColorBrush(Surface),
        CornerRadius = new CornerRadius(10),
        Margin = new Thickness(6),
        Padding = new Thickness(16),
        Child = child,
    };

    private static TextBlock Heading(string text) => new()
    {
        Text = text,
        FontSize = 16,
        FontWeight = FontWeight.SemiBold,
        Foreground = new SolidColorBrush(TextPrimary),
        Margin = new Thickness(0, 0, 0, 8),
    };

    private static TextBlock Line(string author, string body) => new()
    {
        FontSize = 14,
        TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Inlines =
        [
            new Run(author + "  ") { FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(TextPrimary) },
            new Run(body) { Foreground = new SolidColorBrush(TextSecondary) },
        ],
    };
}
