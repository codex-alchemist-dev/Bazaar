using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Bazaar.Client.FirstRun.Tests;
using Bazaar.Client.FirstTask.Avalonia;

namespace Bazaar.Client.FirstTask.Tests;

public class FirstTaskViewHeadlessTests
{
    internal sealed class Sender(FirstTaskOutcome outcome = FirstTaskOutcome.Sent) : IFirstTaskSender
    {
        public string? Text { get; private set; }

        public Task<FirstTaskOutcome> SendAsync(FirstTaskTarget target, string text, CancellationToken cancellationToken = default)
        {
            Text = text;
            return Task.FromResult(outcome);
        }
    }

    internal sealed class Targets : IFirstTaskTargetSource
    {
        public Task<FirstTaskTarget?> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult<FirstTaskTarget?>(new(Guid.NewGuid(), Guid.NewGuid()));
    }

    private static T Find<T>(Control root, string id) where T : Control => FirstRunFrames.Find<T>(root, id);

    private static async Task<Window> ShownAsync(FirstTaskViewModel model)
    {
        var window = new Window { Width = 900, Height = 700, Content = FirstTaskView.Create(model) };
        window.Show();
        await model.StartAsync(TestContext.Current.CancellationToken);
        FirstRunFrames.Settle();
        return window;
    }

    [AvaloniaFact]
    public async Task Typing_and_pressing_Send_posts_the_text_and_locks_the_box()
    {
        var sender = new Sender();
        var model = new FirstTaskViewModel(sender, new Targets());
        var window = await ShownAsync(model);

        Find<TextBox>(window, FirstTaskView.Ids.Text).Text = "write a haiku";
        var send = Find<Button>(window, FirstTaskView.Ids.Send);
        Assert.Contains("primary", send.Classes);
        Assert.True(send.Command!.CanExecute(null));
        send.Command.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        FirstRunFrames.Settle();

        Assert.Equal("write a haiku", sender.Text);
        Assert.False(Find<TextBox>(window, FirstTaskView.Ids.Text).IsEnabled);
        Assert.StartsWith("Sent.", Find<TextBlock>(window, FirstTaskView.Ids.Message).Text);
        Assert.False(AlertShows(window));
    }

    [AvaloniaFact]
    public async Task A_failed_send_keeps_the_text_and_says_so_with_the_alert_icon()
    {
        var model = new FirstTaskViewModel(new Sender(FirstTaskOutcome.Failed), new Targets());
        var window = await ShownAsync(model);
        Find<TextBox>(window, FirstTaskView.Ids.Text).Text = "write a haiku";
        var send = Find<Button>(window, FirstTaskView.Ids.Send);

        send.Command!.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        FirstRunFrames.Settle();

        Assert.Equal("That did not send. Your text is still here. Try again in a moment.", Find<TextBlock>(window, FirstTaskView.Ids.Message).Text);
        Assert.True(AlertShows(window));
        Assert.Equal("write a haiku", Find<TextBox>(window, FirstTaskView.Ids.Text).Text);
        Assert.True(Find<TextBox>(window, FirstTaskView.Ids.Text).IsEnabled);

        // A second failure repeats the same sentence; editing the text afterwards keeps the alert, since nothing has gone through.
        send.Command.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Find<TextBox>(window, FirstTaskView.Ids.Text).Text = "write a limerick";
        FirstRunFrames.Settle();
        Assert.True(AlertShows(window));
    }

    [AvaloniaFact]
    public async Task Tab_reaches_the_box_then_Send()
    {
        var model = new FirstTaskViewModel(new Sender(), new Targets());
        var window = await ShownAsync(model);
        Find<TextBox>(window, FirstTaskView.Ids.Text).Text = "write a haiku";
        FirstRunFrames.Settle();

        var order = FirstRunFrames.TabOrder(window, FirstTaskView.Ids.Text);

        string[] expected = [FirstTaskView.Ids.Text, FirstTaskView.Ids.Send];
        Assert.Equal(expected, order.Where(expected.Contains));
    }

    private static bool AlertShows(Window window) =>
        Find<TextBlock>(window, FirstTaskView.Ids.Message).GetVisualParent() is Grid row
        && row.Children.OfType<Bazaar.Client.Icons.Avalonia.BazaarIcon>().Single().IsVisible;
}
