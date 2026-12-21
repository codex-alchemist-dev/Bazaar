using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Bazaar.Client.FirstRun.Avalonia;
using Bazaar.Client.Icons;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.CompanySetup.Avalonia;

/// <summary>
/// The create-company screen (doc 45 sections 1.1 and 2.6; doc 100 section 4; doc 101 section 1.1): one centred column on the base
/// background, "Step 1 of 3" over the screen's one question in display type, then one raised card per group (the company, the
/// owner, the first agent, language and time, key storage, the confirmation). The three steps are the form, the plan the server
/// checked, and what is next, each with one primary action. A finding the server returns for a field shows under that field and
/// says what to change; the rest list under the form. Controls carry stable automation ids (see <see cref="Ids"/>) so a headless
/// test or the smoke harness can find and drive them. Nothing is focused when it opens (doc 27); Tab follows reading order.
/// </summary>
public static class CompanySetupView
{
    /// <summary>Automation ids of the controls, for tests and the smoke harness.</summary>
    public static class Ids
    {
        public const string Steps = "company-steps";
        public const string Message = "company-message";
        public const string Name = "company-name";
        public const string Slug = "company-slug";
        public const string Owner = "company-owner";
        public const string AgentName = "company-agent-name";
        public const string AgentPurpose = "company-agent-purpose";
        public const string Locale = "company-locale";
        public const string Timezone = "company-timezone";
        public const string KekProvider = "company-kek-provider";
        public const string KekReference = "company-kek-reference";
        public const string NoBackup = "company-no-backup";
        public const string AcceptConstitution = "company-accept-constitution";
        public const string BootstrapCode = "company-bootstrap-code";
        public const string Check = "company-check";
        public const string PlanHash = "company-plan-hash";
        public const string Apply = "company-apply";
        public const string Edit = "company-edit";
        public const string Issues = "company-issues";
        public const string NextStep = "company-next-step";
        public const string Continue = "company-continue";

        /// <summary>The inline error under the field with automation id <paramref name="field"/>.</summary>
        public static string ErrorOf(string field) => field + "-error";
    }

    public static StackPanel Create(CompanySetupViewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var steps = new StepIndicator(3, Ids.Steps);
        var status = FirstRunBlocks.StatusLine(Ids.Message);

        var name = TextField("Company name", Ids.Name, text => model.CompanyName = text);
        var slug = TextField("Company identifier", Ids.Slug, text => model.Slug = text, "Lower-case letters, digits and dashes. It cannot change later.");
        var owner = TextField("Your name", Ids.Owner, text => model.OwnerName = text, "Your agents and teammates see this name.");
        var agentName = TextField("Agent name", Ids.AgentName, text => model.AgentName = text);
        var agentPurpose = TextField("Agent purpose (optional)", Ids.AgentPurpose, text => model.AgentPurpose = text, "One sentence on what this agent helps with.");
        var locale = TextField("Default language", Ids.Locale, text => model.Locale = text);
        var timezone = TextField("Default time zone", Ids.Timezone, text => model.Timezone = text);
        var kekProvider = TextField("Key provider", Ids.KekProvider, text => model.KekProvider = text, "dpapi, systemd-creds, file or env.");
        var kekReference = TextField("Key reference", Ids.KekReference, text => model.KekReference = text, "Where the server finds the key for this provider.");
        var code = TextField("Setup code", Ids.BootstrapCode, text => model.BootstrapCode = text, "The server prints it on its console when it starts.");
        code.Box.PasswordChar = '•';
        var boxes = new[] { name, slug, owner, agentName, agentPurpose, locale, timezone, kekProvider, kekReference, code };

        // Where each field's findings come from in the plan the screen sends (SetupPlanText).
        var byPath = new Dictionary<string, Field>(StringComparer.Ordinal)
        {
            ["install.companyName"] = name,
            ["install.companySlug"] = slug,
            ["owner.displayName"] = owner,
            ["extensions.firstRun.defaultAgentName"] = agentName,
            ["extensions.firstRun.defaultAgentPurpose"] = agentPurpose,
            ["install.locale"] = locale,
            ["install.timezone"] = timezone,
            ["custody.kekProvider"] = kekProvider,
            ["custody.kekRef"] = kekReference,
            ["custody.identityKek"] = kekReference,
        };

        var noBackup = new CheckBox { Content = "I understand no backup target is set yet" };
        AutomationProperties.SetAutomationId(noBackup, Ids.NoBackup);
        noBackup.IsCheckedChanged += (_, _) => model.AcknowledgeNoBackup = noBackup.IsChecked == true;

        var accept = new CheckBox { Content = "I accept the company Constitution, so the first agent can start" };
        AutomationProperties.SetAutomationId(accept, Ids.AcceptConstitution);
        accept.IsCheckedChanged += (_, _) => model.AcceptConstitution = accept.IsChecked == true;

        var check = ThemeVisuals.Primary(FirstRunBlocks.Button("Check the plan", Ids.Check, model.CheckCommand));
        var issues = new StackPanel();
        ThemeBinding.BindLength(issues, "space.sm", gap => issues.Spacing = gap);
        AutomationProperties.SetAutomationId(issues, Ids.Issues);

        var form = new Control[]
        {
            FirstRunBlocks.StepCard("Your company", null, name.Panel, slug.Panel),
            FirstRunBlocks.StepCard(IconKind.User, "You, the owner", null, owner.Panel),
            FirstRunBlocks.StepCard("First agent", "Your first colleague. You can add more later.", agentName.Panel, agentPurpose.Panel),
            FirstRunBlocks.StepCard("Language and time", null, SideBySide(locale.Panel, timezone.Panel)),
            FirstRunBlocks.StepCard("Key storage", "How the server protects the key that seals personal data.", kekProvider.Panel, kekReference.Panel),
            FirstRunBlocks.StepCard("Confirm", null, code.Panel, noBackup, accept),
            issues,
            FirstRunBlocks.Actions(check),
        };

        var planHash = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = ThemeVisuals.MonoSize };
        planHash.Bind(TextBlock.FontFamilyProperty, planHash.GetResourceObservable("Bazaar.font.family.mono"));
        ThemeBinding.BindLength(planHash, "font.size.mono", size => planHash.FontSize = size);
        ThemeBinding.BindBrush(planHash, TextBlock.ForegroundProperty, "color.text.primary");
        AutomationProperties.SetAutomationId(planHash, Ids.PlanHash);
        AutomationProperties.SetName(planHash, "Plan hash");
        var hashBlock = new StackPanel { Children = { ThemeVisuals.Label("Plan hash"), ThemeVisuals.Well(planHash) } };
        ThemeBinding.BindLength(hashBlock, "space.xs", gap => hashBlock.Spacing = gap);
        var apply = ThemeVisuals.Primary(FirstRunBlocks.Button("Create company", Ids.Apply, model.ApplyCommand));
        var edit = FirstRunBlocks.Subtle(FirstRunBlocks.Button("Edit", Ids.Edit, model.EditCommand));
        var review = new Control[]
        {
            FirstRunBlocks.StepCard(
                "Review the plan",
                "The server checked this plan and has changed nothing yet. Creating the company applies exactly this plan.",
                hashBlock,
                FirstRunBlocks.Actions(apply, edit)),
        };

        var nextStep = FirstRunBlocks.Hint("");
        AutomationProperties.SetAutomationId(nextStep, Ids.NextStep);
        var continueToSignIn = ThemeVisuals.Primary(FirstRunBlocks.Button("Continue to sign in", Ids.Continue, model.ContinueCommand));
        var finished = new Control[] { FirstRunBlocks.StepCard("What is next", null, nextStep, FirstRunBlocks.Actions(continueToSignIn)) };

        // The controls inside the groups show and hide with them, so a test or automation that asks a control whether it shows gets the truth.
        var formToggles = form.Concat(boxes.Select(f => (Control)f.Panel)).Concat([noBackup, accept, check]).ToArray();
        var reviewToggles = review.Concat([planHash, apply, edit]).ToArray();
        var finishedToggles = finished.Concat([nextStep, continueToSignIn]).ToArray();
        var lastPhase = model.Phase;
        var failed = false;

        // Phase moves are read where the model reports them, so a move made off the UI thread is not lost before the refresh runs. Back
        // at the form from checking or applying means the server said no; Edit from the review does not.
        void Observe()
        {
            var phase = model.Phase;
            if (phase == lastPhase) return;
            failed = phase == CompanySetupPhase.Form && lastPhase is CompanySetupPhase.Checking or CompanySetupPhase.Applying;
            lastPhase = phase;
        }

        void Refresh()
        {
            var phase = model.Phase;
            var editing = phase is CompanySetupPhase.Form or CompanySetupPhase.Checking;
            var reviewing = phase is CompanySetupPhase.Review or CompanySetupPhase.Applying;
            var done = phase == CompanySetupPhase.Done;
            steps.Current = done ? 2 : reviewing ? 1 : 0;
            status.Set(model.Message, error: failed);
            foreach (var control in formToggles) control.IsVisible = editing;
            foreach (var control in reviewToggles) control.IsVisible = reviewing;
            foreach (var control in finishedToggles) control.IsVisible = done;
            nextStep.Text = model.NextStep;
            foreach (var field in boxes) field.Box.IsEnabled = model.CanEditForm;
            noBackup.IsEnabled = accept.IsEnabled = model.CanEditForm;
            Sync(slug.Box, model.Slug);
            Sync(agentName.Box, model.AgentName);
            Sync(kekProvider.Box, model.KekProvider);
            Sync(kekReference.Box, model.KekReference);
            Sync(timezone.Box, model.Timezone);
            Sync(locale.Box, model.Locale);
            planHash.Text = model.PlanHash ?? "";
            ShowIssues(model.Issues);
        }

        // Each finding goes under its field when the screen has one, phrased with the field's name; the rest list above Check.
        void ShowIssues(IReadOnlyList<SetupIssue> found)
        {
            var perField = new Dictionary<Field, List<string>>();
            issues.Children.Clear();
            foreach (var issue in found)
            {
                if (byPath.TryGetValue(issue.Path, out var field))
                {
                    if (!perField.TryGetValue(field, out var lines)) perField[field] = lines = [];
                    lines.Add(Phrase(field.Label, issue.Message));
                    continue;
                }

                var line = FirstRunBlocks.ErrorLine(Ids.Issues + "-" + issues.Children.Count);
                line.Set(issue.Path.Length == 0 ? issue.Message : $"{issue.Message} ({issue.Path})");
                issues.Children.Add(line.Row);
            }

            foreach (var field in boxes) field.SetError(perField.TryGetValue(field, out var lines) ? string.Join(" ", lines) : null);
            issues.IsVisible = issues.Children.Count > 0 && model.Phase is CompanySetupPhase.Form or CompanySetupPhase.Checking;
        }

        // The model may report from a background continuation; the controls change on the UI thread only.
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(CompanySetupViewModel.Phase)) Observe();
            FirstRunBlocks.OnUiThread(Refresh);
        };
        Refresh();

        var body = FirstRunBlocks.Column(steps, FirstRunBlocks.Header(ThemeVisuals.Display("Create your company"), status.Row));
        foreach (var control in form.Concat(review).Concat(finished)) body.Children.Add(control);
        return body;
    }

    /// <summary>
    /// A finding in words that name the field: the server writes most messages as a predicate ("must be lower-case."), which reads
    /// as a sentence after the field's name; a message that is already a sentence is kept as it is.
    /// </summary>
    internal static string Phrase(string label, string message)
    {
        var text = message.Trim();
        if (text.Length == 0) return label + " needs a change.";
        var sentence = char.IsLower(text[0]) ? label + " " + text : text;
        return sentence.EndsWith('.') ? sentence : sentence + ".";
    }

    // Writes the model's value into a box only when it differs, so typing is never overwritten and a derived slug still shows.
    private static void Sync(TextBox box, string value)
    {
        if (!string.Equals(box.Text ?? "", value, StringComparison.Ordinal)) box.Text = value;
    }

    // Two short fields on one row, sharing the width.
    private static Grid SideBySide(Control left, Control right)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        ThemeBinding.BindLength(grid, "space.md", gap => grid.ColumnSpacing = gap);
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private static Field TextField(string label, string id, Action<string> set, string? hint = null)
    {
        var field = FirstRunBlocks.LabelledField(label, new TextBox(), id, hint);
        field.Box.GetObservable(TextBox.TextProperty).Subscribe(new Observer(text => set(text ?? "")));
        return field;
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
