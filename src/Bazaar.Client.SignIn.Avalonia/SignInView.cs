using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.FirstRun.Avalonia;
using Bazaar.Client.Icons;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.SignIn.Avalonia;

/// <summary>
/// The sign-in screen (doc 45 section 2.6; doc 100 section 4; doc 101 section 1.1): one centred column on the base background with
/// the screen's one question in display type, the state in one sentence, and the two steps (open the server's sign-in page, paste the
/// code it gives) on one raised card each, under a "Step 1 of 2" indicator. The primary action moves with the step: Open sign-in page
/// first, Sign in once the page is open or a code is typed. Failures say what happened and what to do, with the alert icon. Controls
/// carry stable automation ids (see <see cref="Ids"/>) so a headless test or the smoke harness can find and drive them. Nothing is
/// focused when it opens (doc 27); Tab follows reading order.
/// </summary>
public static class SignInView
{
    /// <summary>Automation ids of the controls, for tests and the smoke harness.</summary>
    public static class Ids
    {
        public const string Message = "signin-message";
        public const string Steps = "signin-steps";
        public const string Retry = "signin-retry";
        public const string OpenStep = "signin-open-step";
        public const string OpenPage = "signin-open-page";
        public const string PageAddress = "signin-page-address";
        public const string CodeStep = "signin-code-step";
        public const string Code = "signin-code";
        public const string Submit = "signin-submit";
        public const string SignOut = "signin-sign-out";
    }

    public static StackPanel Create(SignInViewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var status = FirstRunBlocks.StatusLine(Ids.Message);
        var steps = new StepIndicator(2, Ids.Steps);
        var retry = ThemeVisuals.Primary(FirstRunBlocks.Button("Retry", Ids.Retry, model.RetryCommand));

        // Step 1: the server's own page signs the person in (a passkey there), so the client never sees a password or a passkey.
        var open = FirstRunBlocks.Button("Open sign-in page", Ids.OpenPage, model.OpenSignInPageCommand);
        var address = new SelectableTextBlock { Text = model.SignInPageAddress.ToString(), TextWrapping = TextWrapping.Wrap, FontSize = ThemeVisuals.MonoSize };
        address.Bind(TextBlock.FontFamilyProperty, address.GetResourceObservable("Bazaar.font.family.mono"));
        ThemeBinding.BindLength(address, "font.size.mono", size => address.FontSize = size);
        ThemeBinding.BindBrush(address, TextBlock.ForegroundProperty, "color.text.primary");
        AutomationProperties.SetAutomationId(address, Ids.PageAddress);
        AutomationProperties.SetName(address, "Sign-in page address");
        var addressBlock = new StackPanel { Children = { ThemeVisuals.Caption("If no browser opens, go to this address:"), ThemeVisuals.Well(address) } };
        ThemeBinding.BindLength(addressBlock, "space.xs", gap => addressBlock.Spacing = gap);
        var openStep = FirstRunBlocks.StepCard(
            IconKind.Lock,
            "Open the sign-in page",
            "Sign in there with your passkey. The page then gives you a one-time code.",
            FirstRunBlocks.Actions(open),
            addressBlock);
        AutomationProperties.SetAutomationId(openStep, Ids.OpenStep);

        // Step 2: the code, by paste. A bazaar://signin address the system forwards redeems it with no paste at all.
        var code = new TextBox { PlaceholderText = "Sign-in code", PasswordChar = '\0' };
        code.Bind(TextBox.FontFamilyProperty, code.GetResourceObservable("Bazaar.font.family.mono"));
        var codeField = FirstRunBlocks.LabelledField("Sign-in code", code, Ids.Code);
        var submit = FirstRunBlocks.Button("Sign in", Ids.Submit, model.SubmitCodeCommand);
        var codeStep = FirstRunBlocks.StepCard(
            "Paste the code",
            "Paste the code the page shows. It works once.",
            codeField.Panel,
            FirstRunBlocks.Actions(submit));
        AutomationProperties.SetAutomationId(codeStep, Ids.CodeStep);

        var signOut = FirstRunBlocks.Subtle(FirstRunBlocks.Button("Sign out", Ids.SignOut, model.SignOutCommand));

        // What the screen remembers that the model does not: whether the page was opened, and whether the last code was refused.
        var pageOpened = false;
        var refused = false;
        var lastPhase = model.Phase;
        open.Click += (_, _) =>
        {
            pageOpened = true;
            refused = false;
            Refresh();
        };
        code.GetObservable(TextBox.TextProperty).Subscribe(new Observer(text =>
        {
            model.CodeText = text ?? "";
            if (model.CodeText.Length > 0) refused = false;
            Refresh();
        }));

        // Phase moves are read where the model reports them, so a move made off the UI thread is not lost before the refresh runs. A
        // redeem that ends back at signed out was refused, and a new attempt clears that; once signed in, a later sign-out starts over.
        void Observe()
        {
            var phase = model.Phase;
            if (phase == lastPhase) return;
            if (phase == SignInPhase.SigningIn) refused = false;
            else if (lastPhase == SignInPhase.SigningIn && phase == SignInPhase.SignedOut) refused = true;
            if (phase == SignInPhase.SignedIn) pageOpened = refused = false;
            lastPhase = phase;
        }

        void Refresh()
        {
            var phase = model.Phase;
            var waiting = phase is SignInPhase.SignedOut or SignInPhase.SigningIn;
            var onCode = pageOpened || refused || model.CodeText.Length > 0 || phase == SignInPhase.SigningIn;
            status.Set(model.Message, error: phase == SignInPhase.Unreachable || (refused && phase == SignInPhase.SignedOut));
            steps.IsVisible = waiting;
            steps.Current = onCode ? 1 : 0;
            retry.IsVisible = phase is SignInPhase.Unreachable or SignInPhase.NotReady;
            openStep.IsVisible = open.IsVisible = address.IsVisible = waiting;
            codeStep.IsVisible = code.IsVisible = submit.IsVisible = waiting;
            FirstRunBlocks.SetEmphasis(open, primary: !onCode);
            FirstRunBlocks.SetEmphasis(submit, primary: onCode);
            code.IsEnabled = model.CanEnterCode;
            signOut.IsVisible = phase == SignInPhase.SignedIn;
            if (model.CodeText.Length == 0 && code.Text is { Length: > 0 }) code.Text = "";
        }

        // The model may report from a background continuation; the controls change on the UI thread only.
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(SignInViewModel.Phase)) Observe();
            FirstRunBlocks.OnUiThread(Refresh);
        };
        Refresh();

        var header = FirstRunBlocks.Header(ThemeVisuals.Display("Sign in to your company"), status.Row);
        return FirstRunBlocks.Column(steps, header, retry, openStep, codeStep, signOut);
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
