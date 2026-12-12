using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.SignIn.Avalonia;

/// <summary>
/// The sign-in screen's body: a title, the state in words, then the two steps (open the page, paste the code) in one tile with the
/// code's Sign in as the primary action (doc 93 "Apply to screens"; tokens only). Controls carry stable automation ids (see <see cref="Ids"/>) so a headless test or the smoke harness
/// can find and drive them. Nothing is focused when it opens (doc 27, nothing focused by default); Tab reaches each control in order.
/// </summary>
public static class SignInView
{
    /// <summary>Automation ids of the controls, for tests and the smoke harness.</summary>
    public static class Ids
    {
        public const string Message = "signin-message";
        public const string Retry = "signin-retry";
        public const string OpenPage = "signin-open-page";
        public const string PageAddress = "signin-page-address";
        public const string Code = "signin-code";
        public const string Submit = "signin-submit";
        public const string SignOut = "signin-sign-out";
    }

    public static StackPanel Create(SignInViewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var message = ThemeVisuals.Muted("");
        AutomationProperties.SetAutomationId(message, Ids.Message);
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);

        var retry = ThemeVisuals.Primary(Button("Retry", Ids.Retry, model.RetryCommand));
        var open = ThemeVisuals.Secondary(Button("Open sign-in page", Ids.OpenPage, model.OpenSignInPageCommand));
        var address = new SelectableTextBlock { Text = model.SignInPageAddress.ToString(), TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindBrush(address, TextBlock.ForegroundProperty, "color.text.secondary");
        ThemeBinding.BindLength(address, "font.size.small", size => address.FontSize = size);
        AutomationProperties.SetAutomationId(address, Ids.PageAddress);
        AutomationProperties.SetName(address, "Sign-in page address");

        var code = ThemeVisuals.Input(new TextBox { PlaceholderText = "Sign-in code", PasswordChar = '\0' });
        AutomationProperties.SetAutomationId(code, Ids.Code);
        AutomationProperties.SetName(code, "Sign-in code");
        code.GetObservable(TextBox.TextProperty).Subscribe(new Observer(text => model.CodeText = text ?? ""));
        var submit = ThemeVisuals.Primary(Button("Sign in", Ids.Submit, model.SubmitCodeCommand));
        var signOut = ThemeVisuals.Secondary(Button("Sign out", Ids.SignOut, model.SignOutCommand));

        // The two steps sit in one tile, each under a small label, so the order reads at a glance.
        var openStep = Step("1. Open the sign-in page", open, address);
        var codeStep = Step("2. Paste the code it gives you", code, submit);
        var steps = new StackPanel { Children = { openStep, codeStep } };
        ThemeBinding.BindLength(steps, "space.lg", gap => steps.Spacing = gap);
        var stepsTile = ThemeVisuals.Tile(steps);

        void Refresh()
        {
            message.Text = model.Message;
            var phase = model.Phase;
            retry.IsVisible = phase is SignInPhase.Unreachable or SignInPhase.NotReady;
            stepsTile.IsVisible = open.IsVisible = address.IsVisible = code.IsVisible = submit.IsVisible = phase is SignInPhase.SignedOut or SignInPhase.SigningIn;
            code.IsEnabled = model.CanEnterCode;
            signOut.IsVisible = phase == SignInPhase.SignedIn;
            if (model.CodeText.Length == 0 && code.Text is { Length: > 0 }) code.Text = "";
        }

        model.PropertyChanged += (_, _) => Refresh();
        Refresh();

        var body = new StackPanel { Children = { ThemeVisuals.Title("Sign in"), message, retry, stepsTile, signOut } };
        ThemeBinding.BindLength(body, "space.md", gap => body.Spacing = gap);
        return body;
    }

    private static StackPanel Step(string label, params Control[] children)
    {
        var step = new StackPanel { Children = { ThemeVisuals.Label(label) } };
        ThemeBinding.BindLength(step, "space.sm", gap => step.Spacing = gap);
        foreach (var child in children) step.Children.Add(child);
        return step;
    }

    private static Button Button(string text, string id, System.Windows.Input.ICommand command)
    {
        var button = new Button { Content = text, Command = command, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetAutomationId(button, id);
        return button;
    }

    // The first value is the box's starting state, not something the person typed, so it is skipped.
    private sealed class Observer(Action<string?> onNext) : IObserver<string?>
    {
        private bool _first = true;

        public void OnCompleted() { }

        public void OnError(Exception error) { }

        public void OnNext(string? value)
        {
            if (_first)
            {
                _first = false;
                return;
            }

            onNext(value);
        }
    }
}
