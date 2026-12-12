using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.CompanyGrowth.Avalonia;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.CompanyGrowth.Tests;

public sealed class CompanyGrowthPaneTests
{
    private sealed class Port : ICompanyGrowthPort
    {
        public AddAgentInput? Hire { get; private set; }

        public Task<AddAgentOutcome> AddAgentAsync(AddAgentInput input, CancellationToken cancellationToken)
        {
            Hire = input;
            return Task.FromResult(new AddAgentOutcome(AddAgentStatus.Hired, "ada", 1, Guid.NewGuid().ToString("D")));
        }

        public Task<OpenChatOutcome> OpenChatAsync(OpenChatInput input, CancellationToken cancellationToken) =>
            Task.FromResult(new OpenChatOutcome(OpenChatStatus.Opened, Guid.NewGuid().ToString("D"), input.AgentIds));
    }

    [Fact]
    public void The_module_contributes_two_palette_commands_and_one_pane_kind()
    {
        var module = new CompanyGrowthPaneModule();
        Assert.Equal(PaneKinds.CompanyGrowth, module.Id);
        Assert.Equal([CompanyGrowthPaneModule.AddAgentCommandId, CompanyGrowthPaneModule.OpenChatCommandId], CompanyGrowthPaneModule.Commands.Select(c => c.Id));
        Assert.DoesNotContain(CompanyGrowthPaneModule.Commands, c => c.Id.Contains("ctrl", StringComparison.OrdinalIgnoreCase));
    }

    [AvaloniaFact]
    public async Task Typing_into_the_form_and_pressing_Hire_sends_the_request_and_shows_the_notice()
    {
        var port = new Port();
        var pane = new CompanyGrowthPaneViewModel(Descriptor(), new CompanyGrowthViewModel(port));
        var view = CompanyGrowthPaneView.Create(pane);
        var window = new Window { Content = view, Width = 700, Height = 900 };
        window.Show();

        Find<TextBox>(window, "AgentName").Text = "Ada";
        Find<TextBox>(window, "AgentPrompt").Text = "You review code.";
        Find<TextBox>(window, "AgentModels").Text = "freellmapi:m";
        Dispatcher.UIThread.RunJobs();
        Find<Button>(window, "HireButton").RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        for (var i = 0; i < 50 && window.GetVisualDescendants().OfType<TextBlock>().All(t => t.Name != "AddNotice"); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Equal("Ada", port.Hire?.Name);
        Assert.Equal(["freellmapi:m"], port.Hire?.Models);
        Assert.Contains("Ada is hired", Find<TextBlock>(window, "AddNotice").Text);
        // A hired form is cleared, in the model and in the box, so a second press cannot hire the same agent twice. The models stay.
        Assert.Equal("", Find<TextBox>(window, "AgentName").Text ?? "");
        Assert.Equal("", Find<TextBox>(window, "AgentPrompt").Text ?? "");
        Assert.Equal("freellmapi:m", Find<TextBox>(window, "AgentModels").Text);
    }

    [AvaloniaFact]
    public void Without_a_port_the_pane_says_it_is_not_connected()
    {
        var pane = new CompanyGrowthPaneViewModel(Descriptor(), null);
        var window = new Window { Content = CompanyGrowthPaneView.Create(pane) };
        window.Show();
        Assert.Equal(CompanyGrowthPaneViewModel.NotConnectedText, Find<TextBlock>(window, "GrowthNotice").Text);
    }

    private static PaneDescriptor Descriptor() => new(PaneKinds.CompanyGrowth, "Add agent or chat", "", System.Text.Json.JsonElement.Parse("{}"));

    private static T Find<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
}
