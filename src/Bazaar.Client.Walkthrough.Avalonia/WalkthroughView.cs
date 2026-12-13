using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Bazaar.Client.FirstRun.Avalonia;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Walkthrough.Avalonia;

/// <summary>
/// The walkthrough card (doc 45 section 2.9; doc 100 section 4; doc 101 section 1.1): one raised card in the first-run column with a
/// "Step 1 of 5" indicator, the step's title and explanation, a Done pill when the server reports the step's real action as done,
/// and one primary action: the step's own screen when it has one, Next otherwise, and Close walkthrough on the last step. Back, Check
/// progress and Skip walkthrough stay quiet. Controls carry stable automation ids (see <see cref="Ids"/>) for tests and the smoke
/// harness. Nothing is focused when it opens (doc 27) and nothing moves, so reduced motion needs no substitute; colours come from
/// theme tokens (doc 93).
/// </summary>
public static class WalkthroughView
{
    public static class Ids
    {
        public const string Card = "walkthrough-card";
        public const string Progress = "walkthrough-progress";
        public const string Title = "walkthrough-title";
        public const string Body = "walkthrough-body";
        public const string Done = "walkthrough-step-done";
        public const string Action = "walkthrough-action";
        public const string Back = "walkthrough-back";
        public const string Next = "walkthrough-next";
        public const string Skip = "walkthrough-skip";
        public const string Refresh = "walkthrough-refresh";
        public const string Status = "walkthrough-status";
    }

    public static Border Create(WalkthroughViewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var steps = new StepIndicator(WalkthroughText.StepCount, Ids.Progress);
        var title = ThemeVisuals.Title("");
        AutomationProperties.SetAutomationId(title, Ids.Title);
        var body = ThemeVisuals.Body("");
        AutomationProperties.SetAutomationId(body, Ids.Body);
        var done = ThemeVisuals.StatePill("Done", PillState.Healthy);
        AutomationProperties.SetAutomationId(done, Ids.Done);
        var status = FirstRunBlocks.Hint("");
        AutomationProperties.SetAutomationId(status, Ids.Status);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);

        var action = FirstRunBlocks.Button("", Ids.Action, model.ActionCommand);
        var back = FirstRunBlocks.Subtle(FirstRunBlocks.Button("Back", Ids.Back, model.BackCommand));
        var next = FirstRunBlocks.Button("Next", Ids.Next, model.NextCommand);
        var skip = FirstRunBlocks.Button("Skip walkthrough", Ids.Skip, model.SkipCommand);
        var refresh = FirstRunBlocks.Subtle(FirstRunBlocks.Button("Check progress", Ids.Refresh, model.RefreshCommand));

        // The step's moves on the left, in reading order; the quiet ways out on the right.
        var moves = FirstRunBlocks.Actions(action, next, back);
        var exits = FirstRunBlocks.Actions(refresh, skip);
        exits.HorizontalAlignment = HorizontalAlignment.Right;
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { moves, exits } };
        Grid.SetColumn(exits, 1);
        ThemeBinding.BindLength(bar, "space.sm", gap => bar.ColumnSpacing = gap);

        var heading = new StackPanel { Children = { title, body, done } };
        ThemeBinding.BindLength(heading, "space.sm", gap => heading.Spacing = gap);
        var content = new StackPanel { Children = { steps, heading, status, bar } };
        ThemeBinding.BindLength(content, "space.lg", gap => content.Spacing = gap);
        var card = ThemeVisuals.RaisedCard(content);
        card.MaxWidth = FirstRunBlocks.ColumnWidth;
        // It opens the first-run page, so it keeps the column's space above it; the screen under it brings its own.
        ThemeBinding.BindLength(card, "space.xxl", gap => card.Margin = new Thickness(0, gap, 0, 0));
        AutomationProperties.SetAutomationId(card, Ids.Card);
        AutomationProperties.SetName(card, "First-run walkthrough");

        void Refresh()
        {
            var last = model.Step == WalkthroughStep.Done;
            var hasAction = model.ActionLabel is not null;
            card.IsVisible = model.Visible;
            steps.Current = (int)model.Step;
            title.Text = model.Title;
            body.Text = model.Body;
            done.IsVisible = model.IsStepDone;
            action.IsVisible = hasAction;
            action.Content = model.ActionLabel;
            back.IsVisible = model.Step != WalkthroughStep.Welcome;
            next.IsVisible = !last;
            skip.Content = last ? "Close walkthrough" : "Skip walkthrough";
            // One primary per step: the step's own screen, else Next, else (on the last step) closing the walkthrough.
            FirstRunBlocks.SetEmphasis(action, primary: true);
            FirstRunBlocks.SetEmphasis(next, primary: !hasAction);
            FirstRunBlocks.SetEmphasis(skip, primary: last);
            status.Text = model.Status;
            status.IsVisible = model.Status.Length > 0;
        }

        // The model reports from background continuations (it awaits with ConfigureAwait(false)); controls change on the UI thread.
        model.PropertyChanged += (_, _) => FirstRunBlocks.OnUiThread(Refresh);
        Refresh();
        return card;
    }
}
