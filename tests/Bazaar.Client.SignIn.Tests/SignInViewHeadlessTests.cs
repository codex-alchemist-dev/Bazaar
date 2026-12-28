using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Bazaar.Client.FirstRun.Tests;
using Bazaar.Client.SignIn.Avalonia;

namespace Bazaar.Client.SignIn.Tests;

public class SignInViewHeadlessTests
{
    private static T Find<T>(Control root, string id) where T : Control => FirstRunFrames.Find<T>(root, id);

    private static async Task<Window> ShownAsync(SignInViewModel model)
    {
        var window = new Window { Width = 900, Height = 900, Content = SignInView.Create(model) };
        window.Show();
        await model.StartAsync();
        FirstRunFrames.Settle();
        return window;
    }

    [AvaloniaFact]
    public async Task The_screen_walks_from_the_page_to_a_signed_in_state_by_its_controls()
    {
        var service = new FakeService();
        var model = new SignInViewModel(service, new FakeLauncher());
        var window = await ShownAsync(model);

        Assert.True(Find<Button>(window, SignInView.Ids.OpenPage).IsVisible);
        Assert.False(Find<Button>(window, SignInView.Ids.Retry).IsVisible);
        Assert.False(Find<Button>(window, SignInView.Ids.SignOut).IsVisible);
        Assert.Contains("signin?audience=native", Find<SelectableTextBlock>(window, SignInView.Ids.PageAddress).Text);

        Find<TextBox>(window, SignInView.Ids.Code).Text = "abc123";
        Assert.True(model.SubmitCodeCommand.CanExecute(null));
        model.SubmitCodeCommand.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.True(Find<Button>(window, SignInView.Ids.SignOut).IsVisible);
        Assert.False(Find<TextBox>(window, SignInView.Ids.Code).IsVisible);
        Assert.False(Find<StackPanel>(window, SignInView.Ids.Steps + "-bar").IsVisible);
        Assert.Equal("You are signed in.", Find<TextBlock>(window, SignInView.Ids.Message).Text);
    }

    [AvaloniaFact]
    public async Task An_unreachable_server_shows_retry_and_no_code_box()
    {
        var model = new SignInViewModel(new FakeService { Reachability = ServerReachability.Unreachable }, new FakeLauncher());
        var window = await ShownAsync(model);

        Assert.True(Find<Button>(window, SignInView.Ids.Retry).IsVisible);
        Assert.Contains("primary", Find<Button>(window, SignInView.Ids.Retry).Classes);
        Assert.False(Find<TextBox>(window, SignInView.Ids.Code).IsVisible);
        Assert.Contains("Cannot reach", Find<TextBlock>(window, SignInView.Ids.Message).Text);
        Assert.True(AlertShows(window), "An unreachable server is a failure, so the status line carries the alert icon.");
    }

    [AvaloniaFact]
    public async Task The_step_indicator_and_the_primary_action_move_from_the_page_to_the_code()
    {
        var model = new SignInViewModel(new FakeService(), new FakeLauncher());
        var window = await ShownAsync(model);
        var open = Find<Button>(window, SignInView.Ids.OpenPage);
        var submit = Find<Button>(window, SignInView.Ids.Submit);

        Assert.Equal("Step 1 of 2", Find<TextBlock>(window, SignInView.Ids.Steps).Text);
        Assert.Contains("primary", open.Classes);
        Assert.Contains("subtle", submit.Classes);
        Assert.DoesNotContain("primary", submit.Classes);

        // Opening the page is step 1 done: the code is now the one thing to do.
        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FirstRunFrames.Settle();

        Assert.Equal("Step 2 of 2", Find<TextBlock>(window, SignInView.Ids.Steps).Text);
        Assert.Contains("primary", submit.Classes);
        Assert.Contains("subtle", open.Classes);
        Assert.DoesNotContain("primary", open.Classes);
    }

    [AvaloniaFact]
    public async Task Typing_a_code_without_opening_the_page_also_moves_to_step_two()
    {
        var model = new SignInViewModel(new FakeService(), new FakeLauncher());
        var window = await ShownAsync(model);

        Find<TextBox>(window, SignInView.Ids.Code).Text = "abc123";
        FirstRunFrames.Settle();

        Assert.Equal("Step 2 of 2", Find<TextBlock>(window, SignInView.Ids.Steps).Text);
        Assert.Contains("primary", Find<Button>(window, SignInView.Ids.Submit).Classes);
    }

    [AvaloniaFact]
    public async Task A_refused_code_says_what_happened_and_what_to_do_with_the_alert_icon()
    {
        var service = new FakeService { RedeemResult = new SignInResult(SignInOutcome.Refused, "Sign-in was refused. Start again from the sign-in page.") };
        var model = new SignInViewModel(service, new FakeLauncher());
        var window = await ShownAsync(model);
        Assert.False(AlertShows(window));

        Find<TextBox>(window, SignInView.Ids.Code).Text = "abc123";
        model.SubmitCodeCommand.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        FirstRunFrames.Settle();

        Assert.Equal("Sign-in was refused. Start again from the sign-in page.", Find<TextBlock>(window, SignInView.Ids.Message).Text);
        Assert.True(AlertShows(window));
        Assert.Equal("Step 2 of 2", Find<TextBlock>(window, SignInView.Ids.Steps).Text);
        Assert.True(Find<TextBox>(window, SignInView.Ids.Code).IsVisible);

        // Typing a new code clears the failure.
        Find<TextBox>(window, SignInView.Ids.Code).Text = "def456";
        FirstRunFrames.Settle();
        Assert.False(AlertShows(window));
    }

    [AvaloniaFact]
    public async Task Signing_out_starts_again_at_step_one()
    {
        var model = new SignInViewModel(new FakeService(), new FakeLauncher());
        var window = await ShownAsync(model);
        Find<Button>(window, SignInView.Ids.OpenPage).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Find<TextBox>(window, SignInView.Ids.Code).Text = "abc123";
        model.SubmitCodeCommand.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        model.SignOutCommand.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        FirstRunFrames.Settle();

        Assert.Equal("Step 1 of 2", Find<TextBlock>(window, SignInView.Ids.Steps).Text);
        Assert.Contains("primary", Find<Button>(window, SignInView.Ids.OpenPage).Classes);
    }

    [AvaloniaFact]
    public async Task A_refusal_reported_from_a_background_thread_still_shows_as_a_failure()
    {
        // The launch address (bazaar://signin) is redeemed fire-and-forget, so the model's phase moves can land off the UI thread.
        var service = new FakeService { RedeemResult = new SignInResult(SignInOutcome.Refused, "Sign-in was refused. Start again from the sign-in page.") };
        var model = new SignInViewModel(service, new FakeLauncher());
        var window = await ShownAsync(model);

        await Task.Run(() => model.AcceptLaunchAddressAsync("bazaar://signin?code=abc123"), TestContext.Current.CancellationToken);
        FirstRunFrames.Settle();

        Assert.Equal("Sign-in was refused. Start again from the sign-in page.", Find<TextBlock>(window, SignInView.Ids.Message).Text);
        Assert.True(AlertShows(window));
    }

    [AvaloniaFact]
    public async Task Tab_follows_reading_order_from_the_page_to_the_code()
    {
        var model = new SignInViewModel(new FakeService(), new FakeLauncher());
        var window = await ShownAsync(model);
        Find<TextBox>(window, SignInView.Ids.Code).Text = "abc123";
        FirstRunFrames.Settle();

        var order = FirstRunFrames.TabOrder(window, SignInView.Ids.OpenPage);

        string[] expected = [SignInView.Ids.OpenPage, SignInView.Ids.Code, SignInView.Ids.Submit];
        Assert.Equal(expected, order.Where(expected.Contains));
    }

    // The status line's alert icon: the one icon next to the message.
    private static bool AlertShows(Window window) =>
        Find<TextBlock>(window, SignInView.Ids.Message).GetVisualParent() is Grid row
        && row.Children.OfType<Bazaar.Client.Icons.Avalonia.BazaarIcon>().Single().IsVisible;
}
