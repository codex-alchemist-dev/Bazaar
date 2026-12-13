using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Bazaar.Client.CompanySetup.Avalonia;
using Bazaar.Client.FirstRun.Tests;

namespace Bazaar.Client.CompanySetup.Tests;

public class CompanySetupViewHeadlessTests
{
    private static T Find<T>(Control root, string id) where T : Control => FirstRunFrames.Find<T>(root, id);

    private static Window Show(CompanySetupViewModel model)
    {
        var window = new Window { Width = 900, Height = 2400, Content = CompanySetupView.Create(model) };
        window.Show();
        FirstRunFrames.Settle();
        return window;
    }

    private static void FillIn(Window window)
    {
        Find<TextBox>(window, CompanySetupView.Ids.Name).Text = "Example Studio";
        Find<TextBox>(window, CompanySetupView.Ids.Owner).Text = "Dana";
        Find<TextBox>(window, CompanySetupView.Ids.BootstrapCode).Text = "code-123";
        Find<CheckBox>(window, CompanySetupView.Ids.NoBackup).IsChecked = true;
        FirstRunFrames.Settle();
    }

    [AvaloniaFact]
    public async Task The_form_is_filled_by_its_controls_checked_and_applied()
    {
        var service = new FakeSetupService();
        var model = new CompanySetupViewModel(service, new FakeDefaults());
        var window = Show(model);

        Assert.Equal("dpapi", Find<TextBox>(window, CompanySetupView.Ids.KekProvider).Text);
        Assert.False(Find<Button>(window, CompanySetupView.Ids.Apply).IsVisible);

        FillIn(window);
        Assert.Equal("example-studio", Find<TextBox>(window, CompanySetupView.Ids.Slug).Text);
        Assert.True(model.CheckCommand.CanExecute(null));

        model.CheckCommand.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.True(Find<Button>(window, CompanySetupView.Ids.Apply).IsVisible);
        Assert.False(Find<Button>(window, CompanySetupView.Ids.Check).IsVisible);
        Assert.Contains(new string('a', 64), Find<SelectableTextBlock>(window, CompanySetupView.Ids.PlanHash).Text);

        model.ApplyCommand.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.Equal("Your company is created.", Find<TextBlock>(window, CompanySetupView.Ids.Message).Text);
        Assert.True(Find<Button>(window, CompanySetupView.Ids.Continue).IsVisible);
    }

    [AvaloniaFact]
    public async Task The_step_indicator_follows_the_form_the_review_and_what_is_next()
    {
        var model = new CompanySetupViewModel(new FakeSetupService(), new FakeDefaults());
        var window = Show(model);
        string Step() => Find<TextBlock>(window, CompanySetupView.Ids.Steps).Text!;

        Assert.Equal("Step 1 of 3", Step());
        FillIn(window);
        model.CheckCommand.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal("Step 2 of 3", Step());

        model.EditCommand.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal("Step 1 of 3", Step());

        model.CheckCommand.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        model.ApplyCommand.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal("Step 3 of 3", Step());
    }

    [AvaloniaFact]
    public void Each_step_has_one_primary_action_and_edit_is_subtle()
    {
        var model = new CompanySetupViewModel(new FakeSetupService(), new FakeDefaults());
        var window = Show(model);

        Assert.Contains("primary", Find<Button>(window, CompanySetupView.Ids.Check).Classes);
        Assert.Contains("primary", Find<Button>(window, CompanySetupView.Ids.Apply).Classes);
        Assert.Contains("primary", Find<Button>(window, CompanySetupView.Ids.Continue).Classes);
        Assert.Contains("subtle", Find<Button>(window, CompanySetupView.Ids.Edit).Classes);
        Assert.DoesNotContain("primary", Find<Button>(window, CompanySetupView.Ids.Edit).Classes);
    }

    [AvaloniaFact]
    public async Task A_finding_for_a_field_shows_under_it_in_words_that_name_the_field()
    {
        var service = new FakeSetupService
        {
            Validation = new SetupValidation(
                SetupCallOutcome.Invalid,
                null,
                [new SetupIssue("error", "install.companySlug", "must be lower-case letters, digits and dashes."), new SetupIssue("hold", "audit", "The audit store is not ready. Try again in a minute.")],
                "Two things need a change. Fix them, then check the plan again."),
        };
        var model = new CompanySetupViewModel(service, new FakeDefaults());
        var window = Show(model);
        FillIn(window);
        Assert.False(Find<Grid>(window, CompanySetupView.Ids.Slug + "-error-row").IsVisible);

        model.CheckCommand.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        FirstRunFrames.Settle();

        var error = Find<TextBlock>(window, CompanySetupView.Ids.ErrorOf(CompanySetupView.Ids.Slug));
        Assert.Equal("Company identifier must be lower-case letters, digits and dashes.", error.Text);
        Assert.True(Find<Grid>(window, CompanySetupView.Ids.Slug + "-error-row").IsVisible);
        Assert.False(Find<Grid>(window, CompanySetupView.Ids.Name + "-error-row").IsVisible);

        // A finding with no field of its own lists above Check, with its plan path for the operator.
        var general = Find<StackPanel>(window, CompanySetupView.Ids.Issues);
        Assert.True(general.IsVisible);
        Assert.Contains("The audit store is not ready. Try again in a minute. (audit)", Find<TextBlock>(window, CompanySetupView.Ids.Issues + "-0").Text);

        Assert.Equal("Two things need a change. Fix them, then check the plan again.", Find<TextBlock>(window, CompanySetupView.Ids.Message).Text);
        Assert.Equal("Step 1 of 3", Find<TextBlock>(window, CompanySetupView.Ids.Steps).Text);
    }

    [AvaloniaFact]
    public void Tab_follows_reading_order_through_the_form()
    {
        var model = new CompanySetupViewModel(new FakeSetupService(), new FakeDefaults());
        var window = Show(model);
        FillIn(window);

        var order = FirstRunFrames.TabOrder(window, CompanySetupView.Ids.Name);

        string[] expected =
        [
            CompanySetupView.Ids.Name, CompanySetupView.Ids.Slug, CompanySetupView.Ids.Owner, CompanySetupView.Ids.AgentName,
            CompanySetupView.Ids.AgentPurpose, CompanySetupView.Ids.Locale, CompanySetupView.Ids.Timezone, CompanySetupView.Ids.KekProvider,
            CompanySetupView.Ids.KekReference, CompanySetupView.Ids.BootstrapCode, CompanySetupView.Ids.NoBackup,
            CompanySetupView.Ids.AcceptConstitution, CompanySetupView.Ids.Check,
        ];
        Assert.Equal(expected, order.Where(expected.Contains));
    }
}
