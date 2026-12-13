using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Bazaar.Client.CompanySetup.Avalonia;
using Bazaar.Client.FirstRun.Tests;

namespace Bazaar.Client.CompanySetup.Tests;

/// <summary>
/// Frames of the create-company screen with the real bundled themes (doc 101 section 7, unit B7): the form filled in, with one
/// finding from the server under its field, at 1500×950 in Void, Graphite and Paper. PNGs are written only when
/// <c>BAZAAR_SCREENSHOT_DIR</c> is set; the non-blank check always runs.
/// </summary>
public class CompanySetupFramesTests
{
    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public async Task Filled_with_one_finding(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var service = new FakeSetupService
        {
            Validation = new SetupValidation(
                SetupCallOutcome.Invalid,
                null,
                [new SetupIssue("error", "install.companySlug", "is taken on this server. Choose another identifier.")],
                "One field needs a change. Fix it, then check the plan again."),
        };
        var model = new CompanySetupViewModel(service, new FakeDefaults());
        var window = FirstRunFrames.Page(1500, 950, CompanySetupView.Create(model));
        FirstRunFrames.Find<TextBox>(window, CompanySetupView.Ids.Name).Text = "Northwind Studio";
        FirstRunFrames.Find<TextBox>(window, CompanySetupView.Ids.Owner).Text = "Dana Okafor";
        FirstRunFrames.Find<TextBox>(window, CompanySetupView.Ids.BootstrapCode).Text = "code-123";
        FirstRunFrames.Find<CheckBox>(window, CompanySetupView.Ids.NoBackup).IsChecked = true;
        model.CheckCommand.Execute(null);
        await Task.Delay(20, TestContext.Current.CancellationToken);

        FirstRunFrames.Save(window, $"company-filled-error-{themeName}-1500");
        window.Close();
    }
}
