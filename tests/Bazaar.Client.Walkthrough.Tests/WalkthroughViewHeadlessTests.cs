using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Bazaar.Client.FirstRun.Tests;
using Bazaar.Client.Walkthrough.Avalonia;

namespace Bazaar.Client.Walkthrough.Tests;

public class WalkthroughViewHeadlessTests
{
    private static T Find<T>(Control root, string id) where T : Control => FirstRunFrames.Find<T>(root, id);

    private static async Task<(Window Window, WalkthroughViewModel Model)> ShownAsync()
    {
        var model = new WalkthroughViewModel(new FakeStore(), new FakeFacts(WalkthroughFacts.None), new FakeActions());
        var window = new Window { Width = 900, Height = 700, Content = WalkthroughView.Create(model) };
        window.Show();
        await model.StartAsync(TestContext.Current.CancellationToken);
        FirstRunFrames.Settle();
        return (window, model);
    }

    private static async Task NextAsync(Window window)
    {
        Find<Button>(window, WalkthroughView.Ids.Next).Command!.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        FirstRunFrames.Settle();
    }

    [AvaloniaFact]
    public async Task The_card_is_driven_by_its_controls_and_hides_on_skip()
    {
        var (window, _) = await ShownAsync();

        Assert.Equal("Welcome to your company", Find<TextBlock>(window, WalkthroughView.Ids.Title).Text);
        Assert.Equal("Step 1 of 5", Find<TextBlock>(window, WalkthroughView.Ids.Progress).Text);
        Assert.False(Find<Button>(window, WalkthroughView.Ids.Action).IsVisible);

        await NextAsync(window);

        Assert.Equal("Create your company", Find<TextBlock>(window, WalkthroughView.Ids.Title).Text);
        Assert.Equal("Step 2 of 5", Find<TextBlock>(window, WalkthroughView.Ids.Progress).Text);
        Assert.True(Find<Button>(window, WalkthroughView.Ids.Action).IsVisible);
        Assert.Equal("Open create company", Find<Button>(window, WalkthroughView.Ids.Action).Content);

        Find<Button>(window, WalkthroughView.Ids.Skip).Command!.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        FirstRunFrames.Settle();

        Assert.False(Find<Border>(window, WalkthroughView.Ids.Card).IsVisible);
    }

    [AvaloniaFact]
    public async Task One_primary_action_per_step_next_then_the_steps_screen_then_close()
    {
        var (window, _) = await ShownAsync();
        var next = Find<Button>(window, WalkthroughView.Ids.Next);
        var action = Find<Button>(window, WalkthroughView.Ids.Action);
        var skip = Find<Button>(window, WalkthroughView.Ids.Skip);

        // Welcome: Next leads, Back is not offered, Skip is quiet.
        Assert.Contains("primary", next.Classes);
        Assert.False(Find<Button>(window, WalkthroughView.Ids.Back).IsVisible);
        Assert.Contains("subtle", skip.Classes);

        // A step with its own screen: opening it leads and Next goes quiet.
        await NextAsync(window);
        Assert.Contains("primary", action.Classes);
        Assert.Contains("subtle", next.Classes);
        Assert.DoesNotContain("primary", next.Classes);
        Assert.True(Find<Button>(window, WalkthroughView.Ids.Back).IsVisible);

        // The last step: no Next, and closing the walkthrough is the primary action.
        await NextAsync(window);
        await NextAsync(window);
        await NextAsync(window);
        Assert.Equal("Step 5 of 5", Find<TextBlock>(window, WalkthroughView.Ids.Progress).Text);
        Assert.False(next.IsVisible);
        Assert.Equal("Close walkthrough", skip.Content);
        Assert.Contains("primary", skip.Classes);
    }

    [AvaloniaFact]
    public async Task Tab_follows_reading_order_on_the_welcome_step()
    {
        var (window, _) = await ShownAsync();

        var order = FirstRunFrames.TabOrder(window, WalkthroughView.Ids.Next);

        string[] expected = [WalkthroughView.Ids.Next, WalkthroughView.Ids.Refresh, WalkthroughView.Ids.Skip];
        Assert.Equal(expected, order.Where(expected.Contains));
    }

    [AvaloniaFact]
    public async Task A_model_that_reports_from_a_background_thread_still_updates_the_card()
    {
        // The model awaits with ConfigureAwait(false), so a real store answers on a pool thread; the card must not touch controls there.
        var model = new WalkthroughViewModel(new FakeStore(), new FakeFacts(WalkthroughFacts.None), new FakeActions());
        var window = new Window { Width = 900, Height = 700, Content = WalkthroughView.Create(model) };
        window.Show();

        await Task.Run(() => model.StartAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        FirstRunFrames.Settle();

        Assert.True(Find<Border>(window, WalkthroughView.Ids.Card).IsVisible);
        Assert.Equal("Welcome to your company", Find<TextBlock>(window, WalkthroughView.Ids.Title).Text);
    }
}
