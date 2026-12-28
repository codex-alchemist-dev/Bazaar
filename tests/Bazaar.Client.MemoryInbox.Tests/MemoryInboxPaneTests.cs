using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.MemoryInbox.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.MemoryInbox.Tests;

public sealed class MemoryInboxPaneTests
{
    private static MemoryInboxPaneViewModel Pane(MemoryInboxViewModel? model) =>
        new(new PaneDescriptor(PaneKinds.MemoryInbox, "Memory inbox", "", System.Text.Json.JsonElement.Parse("{}")), model);

    private static T? Find<T>(Control root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }

        Assert.True(condition());
    }

    private static void Click(Control root, string name)
    {
        Dispatcher.UIThread.RunJobs();
        Find<Button>(root, name)!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }

    [Fact]
    public void The_module_contributes_one_command_with_a_mnemonic_and_no_ctrl_chord()
    {
        var module = new MemoryInboxPaneModule();
        Assert.Equal(PaneKinds.MemoryInbox, module.Id);
        var command = Assert.Single(MemoryInboxPaneModule.Commands);
        Assert.Equal("nav.memory_inbox", command.Id);
        Assert.DoesNotContain("ctrl", command.Id, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public void Without_a_port_the_pane_says_it_is_not_connected()
    {
        var window = new Window { Content = MemoryInboxPaneView.Create(Pane(null)) };
        window.Show();
        Assert.Equal(MemoryInboxPaneViewModel.NotConnectedText, Find<TextBlock>(window, "InboxNotice")!.Text);
    }

    [AvaloniaFact]
    public async Task Model_text_is_read_only_under_the_untrusted_label_and_promote_decides_it()
    {
        var port = new FakeInboxPort();
        var item = port.Add("Tighten the retry note", text: "# Retry\nthree tries", current: "# Retry\ntwo tries", tainted: true);
        var window = new Window { Content = MemoryInboxPaneView.Create(Pane(new MemoryInboxViewModel(port))), Width = 1100, Height = 800 };
        window.Show();
        var row = "InboxRow-" + item.Id.ToString("N");
        await WaitAsync(() => Find<Button>(window, row) is not null);

        Click(window, row);
        await WaitAsync(() => Find<TextBox>(window, "ProposedText") is not null);

        Assert.True(Find<TextBox>(window, "ProposedText")!.IsReadOnly);
        Assert.True(Find<TextBox>(window, "CurrentText")!.IsReadOnly);
        Assert.Contains("untrusted", Find<TextBlock>(window, "UntrustedLabel")!.Text, StringComparison.Ordinal);
        Assert.Contains("Capped at T1", Find<TextBlock>(window, "SelectedTaint")!.Text, StringComparison.Ordinal);
        Assert.Equal(3, Find<StackPanel>(window, "DiffView")!.Children.Count);

        Click(window, "PromoteT2Button");
        await WaitAsync(() => Find<TextBlock>(window, "SelectedStatus")?.Text == "Promoted");
        Assert.Equal("promote T2", port.Calls.Single(c => c.StartsWith("promote", StringComparison.Ordinal)));
        Assert.Null(Find<Button>(window, "PromoteT2Button"));
    }

    [AvaloniaFact]
    public async Task The_erase_form_sends_nothing_until_the_agent_name_is_typed_into_the_confirm_box()
    {
        var port = new FakeInboxPort();
        var org = new Org();
        var model = new MemoryInboxViewModel(port, org);
        var window = new Window { Content = MemoryInboxPaneView.Create(Pane(model)), Width = 1100, Height = 800 };
        window.Show();
        await WaitAsync(() => Find<Button>(window, "EraseOpenButton") is not null && model.Agents.Count == 1);

        Click(window, "EraseOpenButton");
        await WaitAsync(() => Find<ComboBox>(window, "EraseAgent") is not null);
        Find<ComboBox>(window, "EraseAgent")!.SelectedIndex = 0;
        await WaitAsync(() => model.EraseAgentId is not null);
        Find<ComboBox>(window, "EraseMode")!.SelectedIndex = (int)EraseMode.All;
        await WaitAsync(() => model.EraseSelector == EraseMode.All);

        Click(window, "ErasePreviewButton");
        await WaitAsync(() => Find<Button>(window, "EraseConfirmButton") is not null);
        Assert.False(Find<Button>(window, "EraseConfirmButton")!.IsEnabled);
        Assert.DoesNotContain("erase", port.Calls);

        Find<TextBox>(window, "EraseConfirmBox")!.Text = "Ada";
        await WaitAsync(() => Find<Button>(window, "EraseConfirmButton")!.IsEnabled);
        Click(window, "EraseConfirmButton");
        await WaitAsync(() => port.Calls.Contains("erase"));
        await WaitAsync(() => Find<TextBlock>(window, "EraseNotice")?.Text?.StartsWith("Erased 3", StringComparison.Ordinal) == true);
        Assert.True(port.LastErase!.All);
    }

    [AvaloniaFact]
    public async Task Escape_closes_the_erase_form()
    {
        var model = new MemoryInboxViewModel(new FakeInboxPort(), new Org());
        var window = new Window { Content = MemoryInboxPaneView.Create(Pane(model)), Width = 1100, Height = 800 };
        window.Show();
        await WaitAsync(() => Find<Button>(window, "EraseOpenButton") is not null);
        Click(window, "EraseOpenButton");
        await WaitAsync(() => model.ShowErase);

        Find<Border>(window, "InboxLayout")!.RaiseEvent(new global::Avalonia.Input.KeyEventArgs { RoutedEvent = global::Avalonia.Input.InputElement.KeyDownEvent, Key = global::Avalonia.Input.Key.Escape });
        await WaitAsync(() => !model.ShowErase);
    }

    [AvaloniaFact]
    public async Task J_and_k_move_the_selected_row_with_counts_and_G_and_gg_jump_and_typing_in_a_box_is_left_alone()
    {
        var port = new FakeInboxPort();
        var items = Enumerable.Range(1, 5).Select(i => port.Add("Item " + i)).ToList();
        var model = new MemoryInboxViewModel(port);
        var window = new Window { Content = MemoryInboxPaneView.Create(Pane(model)), Width = 1100, Height = 800 };
        window.Show();
        await WaitAsync(() => model.Items.Count == 5);
        var host = Find<Border>(window, "InboxLayout")!;

        async Task Press(global::Avalonia.Input.Key key, global::Avalonia.Input.KeyModifiers mods = global::Avalonia.Input.KeyModifiers.None, Control? from = null)
        {
            (from ?? host).RaiseEvent(new global::Avalonia.Input.KeyEventArgs { RoutedEvent = global::Avalonia.Input.InputElement.KeyDownEvent, Key = key, KeyModifiers = mods });
            for (var i = 0; i < 5; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(20);
            }
        }

        await Press(global::Avalonia.Input.Key.Enter);
        await WaitAsync(() => model.Selected?.Title == "Item 1");
        await Press(global::Avalonia.Input.Key.D2);
        await Press(global::Avalonia.Input.Key.J);
        await WaitAsync(() => model.Selected?.Title == "Item 3");
        await Press(global::Avalonia.Input.Key.K);
        await WaitAsync(() => model.Selected?.Title == "Item 2");
        await Press(global::Avalonia.Input.Key.G, global::Avalonia.Input.KeyModifiers.Shift);
        await WaitAsync(() => model.Selected?.Title == "Item 5");
        await Press(global::Avalonia.Input.Key.G);
        await Press(global::Avalonia.Input.Key.G);
        await WaitAsync(() => model.Selected?.Title == "Item 1");

        // i focuses the reject box; j typed there does not move the selection.
        await WaitAsync(() => Find<TextBox>(window, "RejectReason") is not null);
        await Press(global::Avalonia.Input.Key.I);
        var box = Find<TextBox>(window, "RejectReason")!;
        Assert.True(box.IsFocused);
        await Press(global::Avalonia.Input.Key.J, from: box);
        Assert.Equal("Item 1", model.Selected!.Title);
    }

    private sealed class Org : Bazaar.Client.Org.IOrgSnapshotSource
    {
        public Task<Bazaar.Client.Org.OrgSnapshot> GetSnapshotAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new Bazaar.Client.Org.OrgSnapshot([], [new Bazaar.Client.Org.OrgAgentSummary(FakeInboxPort.FakeAgent, "Ada")], []));
    }
}
