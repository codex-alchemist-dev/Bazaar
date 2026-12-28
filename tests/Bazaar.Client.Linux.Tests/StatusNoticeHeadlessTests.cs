using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Linux.Tests;

/// <summary>
/// A palette command's notice (default-app status, restart refusal) is an in-window sheet over the main window, not a second OS
/// window (doc 101 section 6 "In-window notices").
/// </summary>
public class StatusNoticeHeadlessTests
{
    [AvaloniaFact]
    public void The_notice_shows_as_a_sheet_over_the_main_window_and_Esc_closes_it()
    {
        var window = new Window { Width = 900, Height = 600, Content = new TextBlock { Text = "shell" } };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        StatusNotice.Show(window, "Restart to apply", "The update is staged; restart Bazaar to finish.");
        Dispatcher.UIThread.RunJobs();

        var sheet = NoticeSheet.Current(window);
        Assert.NotNull(sheet);
        Assert.Contains(sheet, OverlayLayer.GetOverlayLayer(window)!.Children);
        Assert.Empty(window.OwnedWindows);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(NoticeSheet.Current(window));
        window.Close();
    }

    [AvaloniaFact]
    public void A_notice_for_a_window_not_yet_open_waits_for_it_instead_of_opening_its_own()
    {
        var window = new Window { Width = 900, Height = 600, Content = new TextBlock { Text = "shell" } };

        StatusNotice.Show(window, "Default apps", "Done.");
        Assert.Null(NoticeSheet.Current(window));

        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(NoticeSheet.Current(window));
        NoticeSheet.Close(window);
        window.Close();
    }
}
