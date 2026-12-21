using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;

namespace Bazaar.Client.Shell.Tests;

/// <summary>
/// The shared first-run gate both desktop heads use (doc 101 section 6, doc 45 section 2.6): the screen over the hidden shell until first
/// run completes, and the rules for when it does. The heads' own tests drive it through their real composition.
/// </summary>
public class FirstRunGateTests
{
    [AvaloniaFact]
    public void The_gate_hides_the_shell_under_a_modal_screen_until_first_run_completes()
    {
        var screen = new FirstRunScreen(new Border());
        var shell = new Border();
        var shown = 0;

        var gate = FirstRunGate.Compose(screen, shell, () => shown++);

        Assert.Equal([shell, screen.View], gate.Children);
        Assert.False(shell.IsVisible);
        Assert.Contains(FirstRunGate.ModalClass, screen.View.Classes);
        Assert.Equal(0, shown);

        screen.Complete();
        screen.Complete();

        Assert.Equal([shell], gate.Children);
        Assert.True(shell.IsVisible);
        Assert.DoesNotContain(FirstRunGate.ModalClass, screen.View.Classes);
        Assert.Equal(1, shown);
    }

    [AvaloniaFact]
    public void The_modal_class_is_the_one_the_key_layer_stands_aside_for()
    {
        Assert.Equal("bazaar-modal", FirstRunGate.ModalClass);
    }

    [AvaloniaFact]
    public async Task Completing_from_a_background_thread_runs_the_waiting_work_on_the_UI_thread()
    {
        var screen = new FirstRunScreen(new Border());
        var onUiThread = false;
        screen.Then(() => onUiThread = Dispatcher.UIThread.CheckAccess());

        await Task.Run(screen.Complete, TestContext.Current.CancellationToken);
        Assert.False(screen.IsCompleted);
        Dispatcher.UIThread.RunJobs();

        Assert.True(screen.IsCompleted);
        Assert.True(onUiThread);
    }

    [AvaloniaFact]
    public void A_first_run_start_waits_for_the_sign_in_and_the_walkthrough()
    {
        var screen = new FirstRunScreen(new Border());
        var progress = new FirstRunProgress(screen, waitForWalkthrough: true);

        progress.WalkthroughClosed();
        Assert.False(screen.IsCompleted);
        progress.SignedIn();
        Assert.True(screen.IsCompleted);
    }

    [AvaloniaFact]
    public void A_sign_in_start_completes_once_signed_in()
    {
        var screen = new FirstRunScreen(new Border());
        var progress = new FirstRunProgress(screen, waitForWalkthrough: false);

        progress.SignedIn();
        Assert.True(screen.IsCompleted);
    }

    [AvaloniaFact]
    public void A_create_company_start_waits_for_the_company_as_well_as_the_sign_in()
    {
        var screen = new FirstRunScreen(new Border());
        var progress = new FirstRunProgress(screen, waitForWalkthrough: false, waitForCompany: true);

        progress.SignedIn();
        Assert.False(screen.IsCompleted);
        progress.CompanyCreated();
        Assert.True(screen.IsCompleted);
    }
}
