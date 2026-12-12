using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Motion;

namespace Bazaar.Client.Motion.Avalonia.Tests;

/// <summary>
/// The doc 101 section 6 building blocks against a real bundled theme: the type ramp, surfaces, list rows, key chips, empty states,
/// state pills, avatars and member names take the tokens doc 101 sections 1.1 and 2 name.
/// </summary>
public class BuildingBlocksTests
{
    private static Window Host(Control content)
    {
        var window = new Window { Width = 600, Height = 400, Content = content };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static Color ColourOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    [AvaloniaFact]
    public void The_type_ramp_takes_the_doc_100_sizes_weights_families_and_colours()
    {
        using var theme = new BundledTheme("void");
        var display = ThemeVisuals.Display("Create your company");
        var title = ThemeVisuals.Title("Sign in");
        var heading = ThemeVisuals.Heading("Needs you");
        var label = ThemeVisuals.Label("Work loop");
        var caption = ThemeVisuals.Caption("3 min");
        var body = ThemeVisuals.Body("Messages in this chat appear here.");
        var mono = ThemeVisuals.Mono("a1b2c3d");
        var window = Host(new StackPanel { Children = { display, title, heading, label, caption, body, mono } });

        Assert.Equal((28, FontWeight.Bold), (display.FontSize, display.FontWeight));
        Assert.Equal((22, FontWeight.Bold), (title.FontSize, title.FontWeight));
        Assert.Equal((16, FontWeight.Medium), (heading.FontSize, heading.FontWeight));
        Assert.Equal((12, FontWeight.Medium), (label.FontSize, label.FontWeight));
        Assert.Equal(11, caption.FontSize);
        Assert.Equal(14, body.FontSize);
        Assert.Equal(13, mono.FontSize);
        foreach (var block in new[] { display, title, heading })
        {
            Assert.Contains("Space Grotesk", block.FontFamily.ToString(), StringComparison.Ordinal);
        }

        Assert.Contains("Inter", label.FontFamily.ToString(), StringComparison.Ordinal);
        Assert.Contains("JetBrains Mono", mono.FontFamily.ToString(), StringComparison.Ordinal);
        Assert.Equal(theme.Colour("color.text.primary"), ColourOf(display.Foreground));
        Assert.Equal(theme.Colour("color.text.secondary"), ColourOf(label.Foreground));
        Assert.Equal(theme.Colour("color.text.muted"), ColourOf(caption.Foreground));
        // Labels stay in sentence case as written.
        Assert.Equal("Work loop", label.Text);
        // Body text stops at the 72-character reading measure.
        Assert.Equal(ThemeVisuals.ReadingMeasure(14), body.MaxWidth);
        Assert.InRange(body.MaxWidth, 480, 540);
        window.Close();
    }

    [AvaloniaFact]
    public void A_raised_card_and_a_well_sit_on_their_own_surface_steps()
    {
        using var theme = new BundledTheme("graphite");
        var card = ThemeVisuals.RaisedCard(new TextBlock { Text = "x" });
        var well = ThemeVisuals.Well(new TextBlock { Text = "y" });
        var window = Host(new StackPanel { Children = { card, well } });

        Assert.Equal(theme.Colour("color.surface.raised"), ColourOf(card.Background));
        Assert.Equal(theme.Colour("color.border.default"), ColourOf(card.BorderBrush));
        Assert.Equal(new global::Avalonia.CornerRadius(10), card.CornerRadius);
        Assert.Equal(new global::Avalonia.Thickness(16), card.Padding);
        Assert.Equal(0, card.BoxShadow.Count);
        Assert.Equal(theme.Colour("color.surface.sunken"), ColourOf(well.Background));
        Assert.Equal(new global::Avalonia.CornerRadius(6), well.CornerRadius);
        window.Close();
    }

    [AvaloniaFact]
    public void A_list_row_is_44_high_and_shows_hover_press_and_selection_with_the_state_tokens()
    {
        using var theme = new BundledTheme("void");
        var row = ThemeVisuals.ListRow("Staging deploy", "Charles asks for approval", ThemeVisuals.Avatar("Charles Babbage", 3, 32, isAgent: true), ThemeVisuals.Caption("3 min"));
        var window = Host(new StackPanel { Width = 400, Children = { row } });

        Assert.Equal(44, row.MinHeight);
        Assert.True(row.Bounds.Height >= 44);
        Assert.Equal(TextTrimming.CharacterEllipsis, row.TitleText.TextTrimming);
        Assert.Equal(theme.Colour("color.text.secondary"), ColourOf(row.SecondaryText!.Foreground));
        Assert.Equal("Staging deploy", AutomationProperties.GetName(row));
        Assert.Null(row.FillToken);
        Assert.False(row.ShowsSelectionBar);

        var centre = new global::Avalonia.Point(200, row.Bounds.Center.Y);
        window.MouseMove(centre);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("color.state.hover", row.FillToken);
        window.MouseDown(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("color.state.pressed", row.FillToken);
        window.MouseUp(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("color.state.hover", row.FillToken);

        ThemeVisuals.SetSelected(row, true);
        Dispatcher.UIThread.RunJobs();
        Assert.True(row.IsSelected);
        Assert.Equal("color.state.selected", row.FillToken);
        Assert.True(row.ShowsSelectionBar);
        Assert.Contains(":selected", row.Classes);

        ThemeVisuals.SetSelected(row, false);
        window.MouseMove(new global::Avalonia.Point(590, 390));
        Dispatcher.UIThread.RunJobs();
        Assert.Null(row.FillToken);
        Assert.False(row.ShowsSelectionBar);
        window.Close();
    }

    [AvaloniaFact]
    public void Selecting_any_other_control_sets_the_selected_class()
    {
        var card = new Border();
        ThemeVisuals.SetSelected(card, true);
        Assert.Contains(ThemeVisuals.SelectedClass, card.Classes);
        ThemeVisuals.SetSelected(card, false);
        Assert.DoesNotContain(ThemeVisuals.SelectedClass, card.Classes);
    }

    [AvaloniaFact]
    public void A_key_chip_is_mono_at_the_caption_size_in_a_sunken_hairline_well_and_a_hint_line_pairs_chips_with_labels()
    {
        using var theme = new BundledTheme("paper");
        var chip = ThemeVisuals.KeyChip("g d");
        var line = ThemeVisuals.KeyHintLine(("j", "Next"), ("k", "Previous"), ("Enter", "Open"));
        var window = Host(new StackPanel { Children = { chip, line } });

        var text = Assert.IsType<TextBlock>(chip.Child);
        Assert.Contains("JetBrains Mono", text.FontFamily.ToString(), StringComparison.Ordinal);
        Assert.Equal(11, text.FontSize);
        Assert.Equal(theme.Colour("color.surface.sunken"), ColourOf(chip.Background));
        Assert.Equal(theme.Colour("color.border.subtle"), ColourOf(chip.BorderBrush));
        Assert.Equal(new global::Avalonia.CornerRadius(6), chip.CornerRadius);
        Assert.Equal("g d", AutomationProperties.GetName(chip));

        Assert.Equal(3, line.Children.Count);
        var first = Assert.IsType<StackPanel>(line.Children[0]);
        Assert.IsType<Border>(first.Children[0]);
        Assert.Equal("Next", Assert.IsType<TextBlock>(first.Children[1]).Text);
        // A single key is at least square.
        var single = (Border)first.Children[0];
        Assert.True(single.Bounds.Width >= single.Bounds.Height - 0.5);
        window.Close();
    }

    [AvaloniaFact]
    public void An_empty_state_is_a_purpose_line_and_the_next_actions_key()
    {
        using var theme = new BundledTheme("void");
        var empty = ThemeVisuals.EmptyState("Messages in this chat appear here.", "i", "write the first message");
        var window = Host(empty);

        Assert.Equal(2, empty.Children.Count);
        var purpose = Assert.IsType<TextBlock>(empty.Children[0]);
        Assert.Equal("Messages in this chat appear here.", purpose.Text);
        Assert.Equal(theme.Colour("color.text.secondary"), ColourOf(purpose.Foreground));
        var next = Assert.IsType<StackPanel>(empty.Children[1]);
        Assert.Equal("Press", Assert.IsType<TextBlock>(next.Children[0]).Text);
        Assert.Equal("i", Assert.IsType<TextBlock>(Assert.IsType<Border>(next.Children[1]).Child).Text);
        Assert.Equal("to write the first message", Assert.IsType<TextBlock>(next.Children[2]).Text);

        Assert.Single(ThemeVisuals.EmptyState("Nothing waits on you.").Children);
        window.Close();
    }

    [AvaloniaFact]
    public void A_state_pill_shows_the_word_and_the_health_colour_with_full_radius()
    {
        using var theme = new BundledTheme("void");
        var pill = ThemeVisuals.StatePill("Failing", PillState.Failing);
        var window = Host(pill);

        var content = Assert.IsType<StackPanel>(pill.Child);
        var dot = Assert.IsType<Ellipse>(content.Children[0]);
        Assert.Equal(theme.Colour("color.health.failing.background"), ColourOf(dot.Fill));
        Assert.Equal("Failing", Assert.IsType<TextBlock>(content.Children[1]).Text);
        Assert.Equal(pill.Bounds.Height / 2, pill.CornerRadius.TopLeft, 3);
        Assert.Equal("Failing", AutomationProperties.GetName(pill));
        window.Close();
    }

    [AvaloniaFact]
    public void An_avatar_rings_the_initials_in_the_members_hue_and_marks_an_agent_with_a_rounded_square()
    {
        using var theme = new BundledTheme("void");
        var person = ThemeVisuals.Avatar("Ada Lovelace", 13, 40);
        var agent = ThemeVisuals.Avatar("Charles", -1, 40, isAgent: true);
        var window = Host(new StackPanel { Children = { person, agent } });

        Assert.Equal(theme.Colour("color.hue.1"), ColourOf(person.BorderBrush));
        Assert.Equal(theme.Colour("color.hue.11"), ColourOf(agent.BorderBrush));
        Assert.Equal(new global::Avalonia.Thickness(2), person.BorderThickness);
        Assert.Equal(20, person.CornerRadius.TopLeft);
        Assert.True(agent.CornerRadius.TopLeft < 20);
        Assert.Equal("Ada Lovelace", AutomationProperties.GetName(person));
        var face = Assert.IsType<Border>(person.Child);
        Assert.Equal(theme.Colour("color.surface.raised"), ColourOf(face.Background));
        Assert.Equal("AL", Assert.IsType<TextBlock>(face.Child).Text);
        window.Close();
    }

    [Theory]
    [InlineData("Ada Lovelace", "AL")]
    [InlineData("charles", "C")]
    [InlineData("  Grace   Brewster Hopper ", "GH")]
    [InlineData("", "")]
    [InlineData("Ölund Ærø", "ÖÆ")]
    public void Initials_take_the_first_and_last_words(string name, string expected) =>
        Assert.Equal(expected, ThemeVisuals.Initials(name));

    [AvaloniaFact]
    public void A_member_name_and_a_sentence_put_the_actor_in_their_hue()
    {
        using var theme = new BundledTheme("paper");
        var name = ThemeVisuals.MemberName("Charles", 4);
        var sentence = ThemeVisuals.Sentence("Charles", 4, "asks you to approve the staging deploy");
        var window = Host(new StackPanel { Children = { name, sentence } });

        Assert.Equal(theme.Colour("color.hue.4"), ColourOf(name.Foreground));
        var inlines = sentence.Inlines!;
        Assert.Equal(2, inlines.Count);
        var actor = Assert.IsType<Run>(inlines[0]);
        Assert.Equal("Charles", actor.Text);
        Assert.Equal(theme.Colour("color.hue.4"), ColourOf(actor.Foreground));
        Assert.Equal(" asks you to approve the staging deploy", Assert.IsType<Run>(inlines[1]).Text);
        Assert.Equal(theme.Colour("color.text.primary"), ColourOf(sentence.Foreground));
        window.Close();
    }

    [AvaloniaFact]
    public void A_theme_switch_restyles_the_blocks_live()
    {
        var card = ThemeVisuals.RaisedCard(new TextBlock { Text = "x" });
        var avatar = ThemeVisuals.Avatar("Ada", 2, 32);
        var window = Host(new StackPanel { Children = { card, avatar } });
        using (var dark = new BundledTheme("void"))
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(dark.Colour("color.surface.raised"), ColourOf(card.Background));
            Assert.Equal(dark.Colour("color.hue.2"), ColourOf(avatar.BorderBrush));
        }

        using (var light = new BundledTheme("paper"))
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(light.Colour("color.surface.raised"), ColourOf(card.Background));
            Assert.Equal(light.Colour("color.hue.2"), ColourOf(avatar.BorderBrush));
        }

        window.Close();
    }

    [AvaloniaFact]
    public void A_list_row_eases_its_fill_over_the_hover_duration_and_stops_easing_under_reduced_motion_live()
    {
        using var theme = new BundledTheme("void");
        var settings = MotionHost.Settings;
        var before = settings.Setting;
        try
        {
            settings.Setting = MotionLevel.Subtle;
            var row = ThemeVisuals.ListRow("Staging deploy");
            var window = Host(row);
            var transition = Assert.IsType<global::Avalonia.Animation.BrushTransition>(Assert.Single(row.Transitions!));
            Assert.Equal(TimeSpan.FromMilliseconds(80), transition.Duration);

            settings.Setting = MotionLevel.Reduced;
            Assert.Null(row.Transitions);
            settings.Setting = MotionLevel.Subtle;
            Assert.Single(row.Transitions!);

            // Taken off the window and put back, the row picks the motion state up again.
            window.Content = null;
            settings.Setting = MotionLevel.Reduced;
            settings.Setting = MotionLevel.Subtle;
            window.Content = row;
            Dispatcher.UIThread.RunJobs();
            Assert.Single(row.Transitions!);
            window.Close();
        }
        finally
        {
            settings.Setting = before;
        }
    }

    [AvaloniaFact]
    public void A_tiny_avatar_keeps_a_valid_shape()
    {
        var avatar = ThemeVisuals.Avatar("Ann", 0, 6, isAgent: true);
        var face = Assert.IsType<Border>(avatar.Child);
        Assert.True(face.CornerRadius.TopLeft >= 0);
    }
}
