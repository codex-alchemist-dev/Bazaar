using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Accessibility;
using Bazaar.Client.Motion;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Posture;
using Bazaar.Client.Shell;
using Bazaar.Client.Theme;
using Bazaar.Localisation;

namespace Bazaar.Client.Windows.Tests;

/// <summary>
/// Doc 101 section 6, "Windows first-run": the first-run screen must survive <see cref="ShellVisuals.Install"/>. The audit found the
/// window's content swapped for the shell right after the first-run screen was set. These tests drive the head's composition (the
/// gate over the hidden shell, the posture install, the accessibility wrap) the way <c>Program</c> does.
/// </summary>
public class FirstRunGateTests
{
    private static (Window Window, Border Screen, Border Shell, FirstRunScreen FirstRun) Compose()
    {
        var window = new Window { Width = 1500, Height = 950 };
        var screenView = new Border();
        AutomationProperties.SetAutomationId(screenView, "first-run");
        var shell = new Border();
        var firstRun = new FirstRunScreen(screenView);
        // As Program composes a first-run start: the gate is the posture layout's one slot, then the accessibility chrome wraps it.
        ShellVisuals.Install(
            window,
            FirstRunGate.Compose(firstRun, shell),
            null,
            new WindowsMaterialEnvironmentSource(),
            new FlatPostureSource(),
            BundledThemes.Load("void"),
            new MotionSettings(MotionPlatform.Desktop),
            variants: () => LayoutVariants.None);
        ShellHost.Install(window, new SystemLocaleSource(), new AnnouncementGate(TimeProvider.System));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, screenView, shell, firstRun);
    }

    private static bool Shows(Window window, Control control) =>
        window.GetVisualDescendants().Contains(control) && control.IsEffectivelyVisible;

    [AvaloniaFact]
    public void The_first_run_screen_survives_the_shell_install_until_it_completes()
    {
        var (window, screen, shell, firstRun) = Compose();

        Assert.True(Shows(window, screen), "The first-run screen was replaced when the shell installed.");
        Assert.False(shell.IsEffectivelyVisible);
        Assert.Contains(FirstRunGate.ModalClass, screen.Classes);

        firstRun.Complete();
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain(screen, window.GetVisualDescendants());
        Assert.True(Shows(window, shell));
    }

    [AvaloniaFact]
    public void Work_waiting_for_the_shell_runs_once_when_first_run_completes()
    {
        var (_, _, _, firstRun) = Compose();
        var runs = 0;
        firstRun.Then(() => runs++);

        Assert.Equal(0, runs);
        firstRun.Complete();
        firstRun.Complete();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, runs);

        // Asked after the fact, it runs at once.
        firstRun.Then(() => runs++);
        Assert.Equal(2, runs);
    }

    [AvaloniaFact]
    public async Task Completing_from_a_background_thread_swaps_on_the_UI_thread()
    {
        var (window, screen, shell, firstRun) = Compose();

        await Task.Run(firstRun.Complete, TestContext.Current.CancellationToken);
        Assert.True(Shows(window, screen), "The swap waits for the UI thread.");
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain(screen, window.GetVisualDescendants());
        Assert.True(Shows(window, shell));
    }

    [AvaloniaFact]
    public void A_first_run_start_completes_once_signed_in_and_the_walkthrough_is_closed()
    {
        var screen = new FirstRunScreen(new Border());
        var progress = new FirstRunProgress(screen, waitForWalkthrough: true);

        progress.SignedIn();
        Dispatcher.UIThread.RunJobs();
        Assert.False(screen.IsCompleted);

        progress.WalkthroughClosed();
        Dispatcher.UIThread.RunJobs();
        Assert.True(screen.IsCompleted);
    }

    [AvaloniaFact]
    public void A_sign_in_start_completes_as_soon_as_the_device_is_signed_in()
    {
        var screen = new FirstRunScreen(new Border());
        var progress = new FirstRunProgress(screen, waitForWalkthrough: false);
        Assert.False(screen.IsCompleted);

        progress.SignedIn();
        Dispatcher.UIThread.RunJobs();
        Assert.True(screen.IsCompleted);
    }

    [AvaloniaFact]
    public void A_create_company_start_waits_for_the_company_even_when_already_signed_in()
    {
        var screen = new FirstRunScreen(new Border());
        var progress = new FirstRunProgress(screen, waitForWalkthrough: false, waitForCompany: true);

        // A saved session signs in at once; the half-filled form must stay.
        progress.SignedIn();
        Dispatcher.UIThread.RunJobs();
        Assert.False(screen.IsCompleted);

        progress.CompanyCreated();
        Dispatcher.UIThread.RunJobs();
        Assert.True(screen.IsCompleted);
    }

    [AvaloniaFact]
    public void No_first_run_switch_builds_no_screen()
    {
        Assert.Null(FirstRunScreens.TryBuild(["--panes"]));
    }
}
