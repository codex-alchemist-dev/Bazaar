using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.RyuseiFuda.Panes;
using Bazaar.Client.RyuseiFuda.Phone;
using static Bazaar.Client.RyuseiFuda.Avalonia.Tests.BoardFixture;

namespace Bazaar.Client.RyuseiFuda.Avalonia.Tests;

/// <summary>
/// Frames of the board with the real bundled themes (doc 101 section 7 "Frames"): the board pane at 1400×900 in Void, Graphite and Paper
/// with a realistic board and one card selected, and the phone board at 412×915. PNGs are written only when <c>BAZAAR_SCREENSHOT_DIR</c>
/// is set; the non-blank check always runs.
/// </summary>
public class KanbanBoardFramesTests
{
    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public void The_board_pane_frame(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var pane = Pane(Realistic());
        var board = new KanbanBoardView(pane);
        // The board as a desktop tab body: the strip names the pane, so the body has no title of its own (doc 100 section 2).
        var window = new Window { Width = 1400, Height = 900, Content = board };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.surface");
        window.Show();
        Dispatcher.UIThread.RunJobs();

        board.Selection.Select(board.Cards.IndexOf(Id(7)));
        Dispatcher.UIThread.RunJobs();
        Frames.Save(window, "board-" + themeName);
        window.Close();
    }

    [AvaloniaFact]
    public void The_empty_board_frame()
    {
        using var theme = new BundledTheme("void");
        var pane = Pane(Cards());
        var window = new Window { Width = 1400, Height = 900, Content = new KanbanBoardView(pane) };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.surface");
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Frames.Save(window, "board-empty-void");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_phone_board_frame()
    {
        using var theme = new BundledTheme("void");
        var project = Guid.Parse("0196a6f0-0000-7000-8000-0000000000ff");
        var pane = new KanbanPhonePaneViewModel(new PhoneBoardClient(project), project);
        await pane.LoadAsync(TestContext.Current.CancellationToken);
        var window = new Window { Width = 412, Height = 915, Content = KanbanPhonePaneView.Create(pane) };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.base");
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Frames.Save(window, "board-phone-void");
        window.Close();
    }

    // A read-only board service for the phone frame.
    private sealed class PhoneBoardClient(Guid project) : IKanbanBoardClient
    {
        public Task<KanbanPhoneBoard> LoadAsync(Guid projectId, CancellationToken ct) => Task.FromResult(new KanbanPhoneBoard(project,
        [
            new KanbanPhoneCard(Id(1), "Draft the onboarding tour copy", "backlog", 1, [], []),
            new KanbanPhoneCard(Id(5), "Lane keys in the which-key sheet", "ready", 1, [], []),
            new KanbanPhoneCard(Id(7), "Wire the board to the region map", "in_progress", 1, [], []),
            new KanbanPhoneCard(Id(9), "Move the vault index to pg_search", "in_progress", 1, [Id(909)], ["Postgres 18 image"]),
            new KanbanPhoneCard(Id(10), "Status bar connection label", "review", 1, [], []),
            new KanbanPhoneCard(Id(12), "Line icon catalogue", "done", 1, [], []),
        ]));

        public Task<KanbanMoveResult> MoveAsync(Guid projectId, Guid cardId, string toState, long expectedRevision, CancellationToken ct) =>
            Task.FromResult<KanbanMoveResult>(new KanbanMoveResult.Applied(expectedRevision + 1));
    }
}
