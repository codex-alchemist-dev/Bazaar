using Bazaar.Client.Abstractions.Panes;

namespace Bazaar.Client.Core.Tests;

public sealed class PaneRefreshTests
{
    [Fact]
    public async Task Refresh_reloads_every_pane_of_the_kind_and_skips_other_kinds()
    {
        var refresh = new PaneRefresh();
        var board = 0;
        var other = 0;
        refresh.Register("kanban", () => { board++; return Task.CompletedTask; });
        refresh.Register("kanban", () => { board++; return Task.CompletedTask; });
        refresh.Register("vault", () => { other++; return Task.CompletedTask; });

        await refresh.RefreshAsync("kanban");

        Assert.Equal(2, board);
        Assert.Equal(0, other);
    }

    [Fact]
    public async Task A_failing_reload_does_not_stop_the_next_and_an_unknown_kind_is_a_no_op()
    {
        var refresh = new PaneRefresh();
        var ran = false;
        refresh.Register("kanban", () => throw new InvalidOperationException("down"));
        refresh.Register("kanban", () => { ran = true; return Task.CompletedTask; });

        await refresh.RefreshAsync("kanban");
        await refresh.RefreshAsync("nothing");

        Assert.True(ran);
    }
}
