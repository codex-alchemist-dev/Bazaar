using Avalonia.Controls;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Shell;

/// <summary>
/// The first-run screens of a <c>--sign-in</c>, <c>--create-company</c> or <c>--first-run</c> start, with the moment they are
/// finished. Each desktop head's <c>FirstRunScreens.TryBuild</c> makes one; <see cref="FirstRunGate"/> keeps the shell behind it until then.
/// </summary>
public sealed class FirstRunScreen(Control view)
{
    private readonly List<Action> _then = [];

    /// <summary>The screens, as one control.</summary>
    public Control View { get; } = view ?? throw new ArgumentNullException(nameof(view));

    /// <summary>True once first run is finished.</summary>
    public bool IsCompleted { get; private set; }

    /// <summary>Runs <paramref name="action"/> on the UI thread once first run is finished; at once when it already is.</summary>
    public void Then(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (IsCompleted) action();
        else _then.Add(action);
    }

    /// <summary>Marks first run finished. Safe from any thread and more than once; the actions run once, on the UI thread.</summary>
    public void Complete()
    {
        if (Dispatcher.UIThread.CheckAccess()) Finish();
        else Dispatcher.UIThread.Post(Finish);
    }

    private void Finish()
    {
        if (IsCompleted) return;
        IsCompleted = true;
        foreach (var action in _then) action();
        _then.Clear();
    }
}

/// <summary>
/// Tracks what a first run is waiting for (doc 45 section 2.6, doc 101 section 6 "Windows first-run"): the owner signed in; on a
/// <c>--first-run</c> start, the walkthrough closed (finished or skipped), since it guides through creating the company; and when the
/// create-company screen shows without the walkthrough, the company created. When all of them are true the screen completes.
/// </summary>
public sealed class FirstRunProgress(FirstRunScreen screen, bool waitForWalkthrough, bool waitForCompany = false)
{
    private bool _signedIn;
    private bool _walkthroughClosed = !waitForWalkthrough;
    private bool _companyCreated = !waitForCompany;

    /// <summary>This device now holds a session.</summary>
    public void SignedIn() => OnUiThread(() => _signedIn = true);

    /// <summary>The walkthrough is off screen: finished, skipped, or dismissed on an earlier run.</summary>
    public void WalkthroughClosed() => OnUiThread(() => _walkthroughClosed = true);

    /// <summary>The create-company screen finished: the company exists.</summary>
    public void CompanyCreated() => OnUiThread(() => _companyCreated = true);

    // The models report from the UI thread or a background continuation; the flags change on the UI thread only.
    private void OnUiThread(Action mark)
    {
        void Run()
        {
            mark();
            if (_signedIn && _walkthroughClosed && _companyCreated) screen.Complete();
        }

        if (Dispatcher.UIThread.CheckAccess()) Run();
        else Dispatcher.UIThread.Post(Run);
    }
}

/// <summary>
/// Doc 101 section 6, "Windows first-run", shared by the Windows and Linux heads: the first-run screen must survive the shell's
/// install. The gate is the window body while first run lasts: the first-run screen over the shell, which is built and placed but
/// hidden, so neither the posture layout nor a pane opened behind it can take the window. The screen carries the modal class, so keys
/// typed into it never run mnemonics behind it (the head also suspends its key layer until first run completes). When the screen
/// completes it leaves and the shell shows.
/// </summary>
public static class FirstRunGate
{
    /// <summary>The style class the key layer stands aside for while focus is inside it (the mnemonic host's modal class).</summary>
    public const string ModalClass = NoticeSheet.ModalClass;

    /// <summary>The window body for <paramref name="screen"/> over <paramref name="shell"/>; <paramref name="shown"/> runs once the shell shows.</summary>
    public static Panel Compose(FirstRunScreen screen, Control shell, Action? shown = null)
    {
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentNullException.ThrowIfNull(shell);
        screen.View.Classes.Add(ModalClass);
        shell.IsVisible = false;
        var gate = new Panel { Children = { shell, screen.View } };
        screen.Then(() =>
        {
            gate.Children.Remove(screen.View);
            screen.View.Classes.Remove(ModalClass);
            shell.IsVisible = true;
            shown?.Invoke();
        });
        return gate;
    }
}
