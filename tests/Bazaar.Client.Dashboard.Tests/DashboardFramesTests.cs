using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Bazaar.Client.Motion;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Dashboard.Tests;

/// <summary>
/// The dashboard pane as the shell places it (doc 101 section 7 "Frames"): flush on the pane surface under its title, at 1000 by 950,
/// in Void, Graphite and Paper with a realistic model, an empty one in Void, and the server's counts-only answer in Void. PNGs are
/// written only when <c>BAZAAR_SCREENSHOT_DIR</c> is set; the non-blank check always runs.
/// </summary>
[Collection(SettleGroup.Name)]
public class DashboardFramesTests
{
    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public void The_dashboard_with_a_full_day(string themeName) => Render(themeName, Samples.Full, "dashboard-" + themeName, selectSecond: true);

    [AvaloniaFact]
    public void The_empty_dashboard() => Render("void", Samples.Empty, "dashboard-empty-void");

    /// <summary>
    /// The server's counts-only answer: the real <c>GET /dashboard/since-last-seen</c> body the end-to-end test writes when
    /// <c>BAZAAR_DASHBOARD_JSON</c> names a file, otherwise a sample of the same shape.
    /// </summary>
    [AvaloniaFact]
    public void The_dashboard_from_server_counts_only()
    {
        var path = Environment.GetEnvironmentVariable("BAZAAR_DASHBOARD_JSON");
        var json = !string.IsNullOrEmpty(path) && File.Exists(path) ? File.ReadAllText(path) : "{\"sections\":" + Samples.ServerSections + "}";
        Render("void", json, "dashboard-counts-void");
    }

    private static void Render(string themeName, string json, string name, bool selectSecond = false)
    {
        QueueSettle.Reset();
        using var theme = new BundledTheme(themeName);
        var motion = new MotionSettings(MotionPlatform.Desktop) { Setting = MotionLevel.Reduced };
        var view = new DashboardView(Samples.Pane(json), new Samples.FixedTime(Samples.Now), motion);
        // The layout's tab body: flush, the large spacing step around it, scrolling down. The tab strip already names the pane, so the
        // body carries no title of its own (doc 100 section 2).
        var flush = new Border { Child = view };
        ThemeBinding.BindLength(flush, "space.xl", pad => flush.Padding = new Avalonia.Thickness(pad));
        var window = new Window { Width = 1000, Height = 950, Content = new ScrollViewer { Content = flush } };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.surface");
        window.Show();
        Dispatcher.UIThread.RunJobs();
        if (selectSecond) view.Selection.Select(1);
        Dispatcher.UIThread.RunJobs();
        Frames.Save(window, name);
        window.Close();
    }
}
