using Bazaar.Server.Dashboard.WorkLoop;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Dashboard.Sections.Tests;

public class WorkLoopSourceTests
{
    private static readonly DashboardViewer _agent = new(Guid.NewGuid(), "agent");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Reader(WorkLoopFigures f) : IWorkLoopReader
    {
        public DateTimeOffset? Since { get; private set; }

        public Task<WorkLoopFigures> ReadAsync(DateTimeOffset since, CancellationToken ct)
        {
            Since = since;
            return Task.FromResult(f);
        }
    }

    [Fact]
    public async Task Shows_every_figure_as_a_count_or_a_utc_time_for_any_signed_in_caller()
    {
        var figures = new WorkLoopFigures
        {
            OnShift = 2,
            WrappingUp = 1,
            OnBreak = 0,
            OffShift = 3,
            OnVacation = 1,
            CalledIn = 1,
            StalledBeingRevived = 2,
            ResumeWakesSince = 4,
            HandedBackSince = 1,
            PlanningRoundsSince = 1,
            LastPlanningRound = new WorkLoopLast(new DateTimeOffset(2026, 12, 12, 21, 5, 30, TimeSpan.FromHours(2))),
            HandoverNotesSince = 3,
            LastHandoverNote = new WorkLoopLast(null),
        };

        var section = await new WorkLoopSource(new Reader(figures)).ReadAsync(_agent, null, Ct);

        Assert.NotNull(section);
        Assert.Equal("Work loop", section.Title);
        Assert.Equal(
            ["On shift", "Wrapping up", "On break", "Off shift", "On vacation", "Called in", "Stalled cards being revived",
             "Resume wakes since last seen", "Handed back to Ready since last seen", "Planning rounds since last seen", "Last planning round",
             "Handover notes since last seen", "Last handover note"],
            section.Items.Select(i => i.Label));
        Assert.Equal("1", section.Items.Single(i => i.Label == "Called in").Value);
        Assert.Equal("2026-12-12 19:05 UTC", section.Items.Single(i => i.Label == "Last planning round").Value);
        Assert.Equal("never", section.Items.Single(i => i.Label == "Last handover note").Value);
    }

    [Fact]
    public async Task Leaves_out_figures_whose_module_is_missing_and_the_section_when_nothing_is_left()
    {
        var partial = await new WorkLoopSource(new Reader(new WorkLoopFigures { OnShift = 1, LastPlanningRound = null })).ReadAsync(_agent, null, Ct);
        Assert.NotNull(partial);
        Assert.Equal(["On shift"], partial.Items.Select(i => i.Label));

        Assert.Null(await new WorkLoopSource(new Reader(new WorkLoopFigures())).ReadAsync(_agent, null, Ct));
        Assert.Null(await new WorkLoopSource().ReadAsync(_agent, null, Ct));
    }

    [Fact]
    public async Task The_window_is_since_or_the_last_24_hours()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
        var reader = new Reader(new WorkLoopFigures { OnShift = 0 });
        var source = new WorkLoopSource(reader, clock);

        await source.ReadAsync(_agent, null, Ct);
        Assert.Equal(clock.GetUtcNow().AddHours(-24), reader.Since);

        var since = clock.GetUtcNow().AddHours(-2);
        await source.ReadAsync(_agent, since, Ct);
        Assert.Equal(since, reader.Since);
        Assert.Equal("work_loop", source.SectionId);
    }
}
