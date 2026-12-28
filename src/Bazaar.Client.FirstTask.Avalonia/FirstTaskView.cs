using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Bazaar.Client.FirstRun.Avalonia;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.FirstTask.Avalonia;

/// <summary>
/// The first-task composer (doc 45 section 2.10; doc 100 section 4; doc 101 section 1.1): the first-run column with the screen's one
/// question in display type, the state in one sentence, and one raised card holding the task box and Send, the primary action. A
/// failed send says so and keeps the text. Controls carry stable automation ids (see <see cref="Ids"/>). Nothing is focused when it
/// opens (doc 27); Tab reaches the box, then Send. Enter adds a line; Send is a button (no chords).
/// </summary>
public static class FirstTaskView
{
    public static class Ids
    {
        public const string Message = "firsttask-message";
        public const string Text = "firsttask-text";
        public const string Send = "firsttask-send";
    }

    /// <summary>The task box's least height: four lines of body text, so the box reads as a place to write a paragraph.</summary>
    private const double _boxLines = 4;

    public static StackPanel Create(FirstTaskViewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var status = FirstRunBlocks.StatusLine(Ids.Message);
        var text = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxLength = FirstTaskViewModel.MaxLength,
            PlaceholderText = "For example: summarise the repository and list three things to tidy up.",
        };
        // Four lines at about one and a half times the body size, plus one more for the box's own padding.
        ThemeBinding.BindLength(text, "font.size.body", size => text.MinHeight = size * 1.5 * (_boxLines + 1));
        var field = FirstRunBlocks.LabelledField("Task", text, Ids.Text, $"Up to {FirstTaskViewModel.MaxLength} characters. Your agent sees it as a message in the group chat.");
        text.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty && model.Text != (text.Text ?? "")) model.Text = text.Text ?? "";
        };

        // A send that ends with a new sentence and nothing sent failed; the model keeps the text and says what to do. The alert stays
        // until a send goes through, since the model repeats the same sentence on each failure.
        var attempted = false;
        var failed = false;
        var send = ThemeVisuals.Primary(FirstRunBlocks.Button("Send", Ids.Send, new AttemptCommand(model.SendCommand, () => attempted = true)));
        // The screen's question already names the group, so the card holds just the field and Send.
        var group = new StackPanel { Children = { field.Panel, FirstRunBlocks.Actions(send) } };
        ThemeBinding.BindLength(group, "space.md", gap => group.Spacing = gap);
        var card = ThemeVisuals.RaisedCard(group);

        void Refresh()
        {
            status.Set(model.Message, error: failed && !model.Sent);
            text.IsEnabled = !model.Sent;
        }

        // The model reports from background continuations (it awaits with ConfigureAwait(false)); controls change on the UI thread.
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(FirstTaskViewModel.Message) && attempted) failed = !model.Sent;
            FirstRunBlocks.OnUiThread(Refresh);
        };
        Refresh();

        return FirstRunBlocks.Column(FirstRunBlocks.Header(ThemeVisuals.Display("What should your agent do first?"), status.Row), card);
    }

    // Notes that the person asked to send, whichever way the command ran (a click, a key, automation), then runs it.
    private sealed class AttemptCommand(System.Windows.Input.ICommand inner, Action attempted) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add => inner.CanExecuteChanged += value;
            remove => inner.CanExecuteChanged -= value;
        }

        public bool CanExecute(object? parameter) => inner.CanExecute(parameter);

        public void Execute(object? parameter)
        {
            attempted();
            inner.Execute(parameter);
        }
    }
}
