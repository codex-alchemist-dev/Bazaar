using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Motion;

namespace Bazaar.Client.Motion.Avalonia.Tests;

/// <summary>
/// The in-window notice sheet (doc 101 section 6; doc 93 desktop motion "Dialog fade and 6 px drop"): over the window's content, not
/// a new window; Esc and Enter close it; it never takes the focus itself (doc 45, doc 100 section 3.4), Tab takes it in and closing
/// brings it back; notices queue and never stack; reduced motion has no travel.
/// </summary>
public class NoticeSheetTests
{
    private static (Window Window, TextBox Field) OpenWindow()
    {
        var field = new TextBox { Text = "draft" };
        var window = new Window { Width = 900, Height = 600, Content = new StackPanel { Children = { field } } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        field.Focus();
        Dispatcher.UIThread.RunJobs();
        return (window, field);
    }

    private static Border Card(Window window) => (Border)((Grid)NoticeSheet.Current(window)!).Children[1];

    private static Button Ok(Window window) => (Button)((Grid)NoticeSheet.Current(window)!).Tag!;

    [AvaloniaFact]
    public void A_notice_is_a_sheet_on_the_windows_overlay_layer_covering_the_content()
    {
        using var theme = new BundledTheme("void");
        var (window, _) = OpenWindow();

        NoticeSheet.Show(window, "Default apps", "Bazaar is registered for bazaar: links.");
        Dispatcher.UIThread.RunJobs();

        var sheet = Assert.IsType<Grid>(NoticeSheet.Current(window));
        var layer = OverlayLayer.GetOverlayLayer(window)!;
        Assert.Contains(sheet, layer.Children);
        Assert.Equal(window.Bounds.Size, sheet.Bounds.Size);
        var scrim = Assert.IsType<Border>(sheet.Children[0]);
        Assert.Equal(theme.Definition.Tokens["material.scrim.opacity"], scrim.Opacity.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var card = Card(window);
        Assert.Equal(theme.Colour("color.surface.overlay"), ((ISolidColorBrush)card.Background!).Color);
        Assert.Equal(new global::Avalonia.CornerRadius(14), card.CornerRadius);
        var stack = Assert.IsType<StackPanel>(card.Child);
        Assert.Equal("Default apps", Assert.IsType<TextBlock>(stack.Children[0]).Text);
        Assert.Equal("Bazaar is registered for bazaar: links.", Assert.IsType<TextBlock>(stack.Children[1]).Text);
        Assert.Equal("OK", Ok(window).Content);
        Assert.Contains("primary", Ok(window).Classes);
        // No second OS window: nothing is owned by the window, and the sheet lives in its visual tree.
        Assert.Empty(window.OwnedWindows);
        Assert.Same(window, TopLevel.GetTopLevel(sheet));
        NoticeSheet.Close(window);
        window.Close();
    }

    [AvaloniaFact]
    public void A_notice_shown_by_the_program_leaves_the_focus_where_it_was_and_Esc_closes_it()
    {
        using var theme = new BundledTheme("void");
        var (window, field) = OpenWindow();

        NoticeSheet.Show(window, "Restart to apply", "The update is staged.");
        Dispatcher.UIThread.RunJobs();
        Assert.True(field.IsFocused);
        Assert.False(Ok(window).IsFocused);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(NoticeSheet.Current(window));
        Assert.Empty(OverlayLayer.GetOverlayLayer(window)!.Children.OfType<Grid>());
        Assert.True(field.IsFocused);
        Assert.Equal("draft", field.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Tab_takes_the_focus_into_the_notice_and_closing_it_brings_the_focus_back()
    {
        using var theme = new BundledTheme("void");
        var (window, field) = OpenWindow();
        NoticeSheet.Show(window, "Restart to apply", "The update is staged.");
        Dispatcher.UIThread.RunJobs();

        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Ok(window).IsFocused);
        // From inside, Tab cycles in the card: OK is its only stop.
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Ok(window).IsFocused);

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(NoticeSheet.Current(window));
        Assert.True(field.IsFocused);
        window.Close();
    }

    [AvaloniaFact]
    public void Typed_text_never_reaches_the_text_box_behind_a_notice()
    {
        using var theme = new BundledTheme("void");
        var (window, field) = OpenWindow();
        NoticeSheet.Show(window, "Default apps", "Done.");
        Dispatcher.UIThread.RunJobs();

        window.KeyTextInput("x");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("draft", field.Text);
        NoticeSheet.Close(window);
        window.Close();
    }

    [AvaloniaFact]
    public void The_card_is_an_assertive_live_region_and_takes_the_windows_sheet_material_when_there_is_one()
    {
        using var theme = new BundledTheme("graphite");
        var (window, _) = OpenWindow();
        var translucent = new SolidColorBrush(Color.FromArgb(200, 31, 36, 46));
        window.Resources[NoticeSheet.SheetBrushKey] = translucent;

        NoticeSheet.Show(window, "Default apps", "Done.");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(global::Avalonia.Automation.AutomationLiveSetting.Assertive, global::Avalonia.Automation.AutomationProperties.GetLiveSetting(Card(window)));
        Assert.Same(translucent, Card(window).Background);
        NoticeSheet.Close(window);
        window.Close();
    }

    [AvaloniaFact]
    public void Enter_closes_and_keys_do_not_reach_the_content_behind()
    {
        using var theme = new BundledTheme("void");
        var (window, field) = OpenWindow();
        var seen = new List<Key>();
        window.KeyDown += (_, e) => seen.Add(e.Key);

        NoticeSheet.Show(window, "Default apps", "Done.");
        Dispatcher.UIThread.RunJobs();
        window.KeyPressQwerty(PhysicalKey.J, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(seen);
        Assert.NotNull(NoticeSheet.Current(window));

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(NoticeSheet.Current(window));
        Assert.Empty(seen);
        Assert.Equal("draft", field.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Notices_queue_and_never_stack()
    {
        using var theme = new BundledTheme("graphite");
        var (window, field) = OpenWindow();

        NoticeSheet.Show(window, "First", "One.");
        NoticeSheet.Show(window, "Second", "Two.");
        NoticeSheet.Show(window, "Third", "Three.");
        Dispatcher.UIThread.RunJobs();
        var layer = OverlayLayer.GetOverlayLayer(window)!;
        Assert.Single(layer.Children.OfType<Grid>());
        Assert.Equal(2, NoticeSheet.Queued(window));
        Assert.Equal("First", ((TextBlock)((StackPanel)Card(window).Child!).Children[0]).Text);

        NoticeSheet.Close(window);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(layer.Children.OfType<Grid>());
        Assert.Equal("Second", ((TextBlock)((StackPanel)Card(window).Child!).Children[0]).Text);
        Assert.True(field.IsFocused);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Third", ((TextBlock)((StackPanel)Card(window).Child!).Children[0]).Text);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(NoticeSheet.Current(window));
        Assert.Equal(0, NoticeSheet.Queued(window));
        // The focus never left the field.
        Assert.True(field.IsFocused);
        window.Close();
    }

    [AvaloniaFact]
    public void The_OK_button_closes_the_notice()
    {
        using var theme = new BundledTheme("paper");
        var (window, _) = OpenWindow();
        NoticeSheet.Show(window, "Default apps", "Done.");
        Dispatcher.UIThread.RunJobs();

        Ok(window).RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Null(NoticeSheet.Current(window));
        window.Close();
    }

    [AvaloniaFact]
    public void A_window_that_is_not_open_yet_shows_the_notice_when_it_opens()
    {
        using var theme = new BundledTheme("void");
        var window = new Window { Width = 800, Height = 500, Content = new TextBlock { Text = "content" } };

        NoticeSheet.Show(window, "Default apps", "Done.");
        Assert.Null(NoticeSheet.Current(window));
        Assert.Equal(1, NoticeSheet.Queued(window));

        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(NoticeSheet.Current(window));
        Assert.Contains(NoticeSheet.Current(window)!, OverlayLayer.GetOverlayLayer(window)!.Children);
        NoticeSheet.Close(window);
        window.Close();
    }

    [AvaloniaFact]
    public void The_card_fades_and_drops_6_px_and_reduced_motion_only_fades()
    {
        using var theme = new BundledTheme("void");
        var settings = MotionHost.Settings;
        var before = settings.Setting;
        try
        {
            settings.Setting = MotionLevel.Subtle;
            var (window, _) = OpenWindow();
            NoticeSheet.Show(window, "Moving", "Drops in.");
            var card = Card(window);
            Assert.Equal(0, card.Opacity);
            Assert.Equal(-NoticeSheet.DropDistance, ((TranslateTransform)card.RenderTransform!).Y);
            NoticeSheet.Close(window);

            settings.Setting = MotionLevel.Reduced;
            NoticeSheet.Show(window, "Still", "Fades only.");
            card = Card(window);
            Assert.Equal(0, card.Opacity);
            Assert.Equal(0, ((TranslateTransform)card.RenderTransform!).Y);
            NoticeSheet.Close(window);
            window.Close();
        }
        finally
        {
            settings.Setting = before;
        }
    }

    [AvaloniaFact]
    public void A_notice_opens_at_rest_after_its_entrance()
    {
        using var theme = new BundledTheme("void");
        var (window, _) = OpenWindow();
        NoticeSheet.Show(window, "Default apps", "Done.");
        var card = Card(window);
        for (var i = 0; i < 40 && card.Opacity < 1; i++)
        {
            Thread.Sleep(20);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Equal(1, card.Opacity);
        Assert.Equal(0, ((TranslateTransform)card.RenderTransform!).Y);
        NoticeSheet.Close(window);
        window.Close();
    }

    [AvaloniaFact]
    public void A_hidden_window_shows_its_notice_once_it_is_visible_again()
    {
        using var theme = new BundledTheme("void");
        var (window, _) = OpenWindow();
        window.Hide();
        Dispatcher.UIThread.RunJobs();

        NoticeSheet.Show(window, "Default apps", "Done.");
        Dispatcher.UIThread.RunJobs();
        Assert.Null(NoticeSheet.Current(window));

        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(NoticeSheet.Current(window));
        NoticeSheet.Close(window);
        window.Close();
    }

    [AvaloniaFact]
    public void The_sheet_is_marked_modal_and_lets_Space_reach_OK()
    {
        using var theme = new BundledTheme("void");
        var (window, _) = OpenWindow();
        NoticeSheet.Show(window, "Default apps", "Done.");
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(NoticeSheet.ModalClass, NoticeSheet.Current(window)!.Classes);

        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(NoticeSheet.Current(window));
        window.Close();
    }

    [AvaloniaFact]
    public void The_card_takes_the_overlay_shadow_and_drops_it_for_a_theme_without_one()
    {
        using var theme = new BundledTheme("paper");
        var (window, _) = OpenWindow();
        NoticeSheet.Show(window, "Default apps", "Done.");
        Dispatcher.UIThread.RunJobs();
        var card = Card(window);
        Assert.Equal(1, card.BoxShadow.Count);
        Assert.Equal(8, card.BoxShadow[0].OffsetY);

        window.Resources["Bazaar.elevation.overlay.opacity"] = 0.0;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, card.BoxShadow.Count);
        NoticeSheet.Close(window);
        window.Close();
    }
}
