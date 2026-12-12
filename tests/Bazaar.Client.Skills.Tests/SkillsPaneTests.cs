using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Skills.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Skills.Tests;

public sealed class SkillsPaneTests
{
    private static SkillsPaneViewModel Pane(SkillsViewModel? model) =>
        new(new PaneDescriptor(PaneKinds.Skills, "Skills", "", System.Text.Json.JsonElement.Parse("{}")), model);

    private static T? Find<T>(Control root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    [Fact]
    public void The_module_contributes_one_command_with_a_mnemonic_and_no_ctrl_chord()
    {
        var module = new SkillsPaneModule();
        Assert.Equal(PaneKinds.Skills, module.Id);
        var command = Assert.Single(SkillsPaneModule.Commands);
        Assert.Equal("nav.skills", command.Id);
        Assert.DoesNotContain("ctrl", command.Id, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public void Without_a_port_the_pane_says_it_is_not_connected()
    {
        var window = new Window { Content = SkillsPaneView.Create(Pane(null)) };
        window.Show();
        Assert.Equal(SkillsPaneViewModel.NotConnectedText, Find<TextBlock>(window, "SkillsNotice")!.Text);
    }

    [AvaloniaFact]
    public async Task Clicking_a_row_shows_the_text_read_only_and_reviewed_without_a_gate_offers_no_approve()
    {
        var port = new FakeSkillsPort();
        var d = port.AddFolder("alpha", "# Alpha\nDo it.");
        port.Versions.Add(new SkillVersionInfo("alpha", d, SkillVersionState.Reviewed, "external", "Alpha", 14, null));
        var window = new Window { Content = SkillsPaneView.Create(Pane(new SkillsViewModel(port))), Width = 1000, Height = 800 };
        window.Show();
        for (var i = 0; i < 50 && Find<Button>(window, $"SkillRow-alpha-{d[..12]}") is null; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }

        Find<Button>(window, $"SkillRow-alpha-{d[..12]}")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 50 && Find<TextBox>(window, "File-SKILL.md") is null; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }

        var box = Find<TextBox>(window, "File-SKILL.md")!;
        Assert.True(box.IsReadOnly);
        Assert.Equal("# Alpha\nDo it.", box.Text);
        Assert.Equal("reviewed", Find<TextBlock>(window, "SelectedState")!.Text);
        Assert.Null(Find<Button>(window, "ApproveButton"));
        Assert.Equal(SkillsViewModel.NoSigningDeviceText, Find<TextBlock>(window, "ApproveHint")!.Text);
        Assert.Contains("hard taint", Find<TextBlock>(window, "SelectedTaint")!.Text, StringComparison.Ordinal);
    }
}
