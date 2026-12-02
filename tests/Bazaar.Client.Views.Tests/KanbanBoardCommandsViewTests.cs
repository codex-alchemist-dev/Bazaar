using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.RyuseiFuda.Board;
using Bazaar.Client.RyuseiFuda.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Views.Tests;

/// <summary>The owner board commands pane (doc 12): the buttons run the commands and the pane shows the server's answer.</summary>
public class KanbanBoardCommandsViewTests
{
    private static readonly Guid _project = Guid.CreateVersion7();
    private static readonly Guid _a = Guid.CreateVersion7();
    private static readonly Guid _b = Guid.CreateVersion7();

    private static readonly string[] _buttons = ["Create or rename board", "Pin card", "Add edge", "Remove edge"];

    private sealed class FakeClient : IKanbanBoardCommandClient
    {
        public List<string> Calls { get; } = [];
        public EdgeResult Edge { get; set; } = new EdgeResult.Added();

        public Task<CreateBoardResult> CreateBoardAsync(string name, Guid? projectId, CancellationToken ct)
        {
            Calls.Add($"create:{name}");
            return Task.FromResult<CreateBoardResult>(new CreateBoardResult.Applied(_project));
        }

        public Task<PinCardResult> PinCardAsync(Guid projectId, Guid gcId, Guid messageId, string title, CancellationToken ct)
        {
            Calls.Add($"pin:{title}");
            return Task.FromResult<PinCardResult>(new PinCardResult.Refused("The message is in another GC."));
        }

        public Task<EdgeResult> AddEdgeAsync(Guid projectId, Guid blockerId, Guid blockedId, CancellationToken ct)
        {
            Calls.Add("add");
            return Task.FromResult(Edge);
        }

        public Task<EdgeResult> RemoveEdgeAsync(Guid projectId, Guid blockerId, Guid blockedId, CancellationToken ct)
        {
            Calls.Add("remove");
            return Task.FromResult(Edge);
        }
    }

    private static (Control View, FakeClient Client) Build(bool connected = true)
    {
        var client = new FakeClient();
        var context = connected ? new PaneModuleContext().With<IKanbanBoardCommandClient>(client) : new PaneModuleContext();
        var registry = PaneRegistry.Compose([new KanbanBoardCommandsPaneModule()], context);
        var model = JsonSerializer.SerializeToElement(new
        {
            projectId = _project,
            cards = new[] { new { id = _a, title = "Design" }, new { id = _b, title = "Build" } },
        });
        var pane = registry.Create(new PaneDescriptor(PaneKinds.RyuseiBoardCommands, "Board commands", string.Empty, model));
        return (registry.CreateView(pane), client);
    }

    private static T Named<T>(Control root, string name)
        where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetName(c) == name);

    private static async Task ClickAsync(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(100);
    }

    [AvaloniaFact]
    public async Task Create_board_runs_the_command_and_shows_the_result()
    {
        (Control view, FakeClient client) = Build();
        Named<TextBox>(view, "Board name").Text = "Launch";

        await ClickAsync(Named<Button>(view, "Create or rename board"));

        Assert.Equal(["create:Launch"], client.Calls);
        Assert.StartsWith("Board saved", Named<TextBlock>(view, "Board command result").Text);
    }

    [AvaloniaFact]
    public async Task A_refused_pin_shows_the_servers_reason()
    {
        (Control view, FakeClient client) = Build();
        Named<TextBox>(view, "Card title").Text = "Ship it";
        Named<TextBox>(view, "GC id").Text = Guid.CreateVersion7().ToString();
        Named<TextBox>(view, "Message id").Text = Guid.CreateVersion7().ToString();

        await ClickAsync(Named<Button>(view, "Pin card"));

        Assert.Equal(["pin:Ship it"], client.Calls);
        Assert.Contains("The message is in another GC.", Named<TextBlock>(view, "Board command result").Text);
    }

    [AvaloniaFact]
    public async Task The_pickers_list_the_boards_cards_and_a_cycle_refusal_is_shown()
    {
        (Control view, FakeClient client) = Build();
        client.Edge = new EdgeResult.Cycle([_a, _b, _a]);
        var blocker = Named<ComboBox>(view, "Blocker (finishes first)");
        var blocked = Named<ComboBox>(view, "Blocked (waits)");
        Assert.Equal(["Design", "Build"], blocker.Items.Cast<string>());

        blocker.SelectedIndex = 1;
        blocked.SelectedIndex = 0;
        await ClickAsync(Named<Button>(view, "Add edge"));

        Assert.Equal(["add"], client.Calls);
        Assert.Contains("cycle", Named<TextBlock>(view, "Board command result").Text, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public void Without_a_client_the_buttons_are_disabled()
    {
        (Control view, _) = Build(connected: false);

        Assert.All(_buttons, name => Assert.False(Named<Button>(view, name).IsEnabled));
    }
}
