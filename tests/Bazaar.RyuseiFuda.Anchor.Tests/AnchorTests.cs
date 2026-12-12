using Bazaar.Server.Agents;
using Bazaar.RyuseiFuda.Intake;
using Bazaar.RyuseiFuda.Roadmap;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Presence.Sources.Abstractions;

namespace Bazaar.RyuseiFuda.Anchor.Tests;

public sealed class AnchorTests
{
    private sealed class Objs(params IntakeObjective[] all) : IIntakeObjectives
    {
        public Task<IReadOnlyList<IntakeObjective>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<IntakeObjective>>(all);
    }

    private sealed class Kinds(TurnGcKind kind) : IGcKindLookup
    {
        public ValueTask<GcKindInfo> LookupAsync(Guid gcId, CancellationToken ct) => ValueTask.FromResult(new GcKindInfo(kind));
    }

    private static IntakeObjective Obj(string title, RoadmapStatus s = RoadmapStatus.Active) => new("objectives/" + title.Replace(' ', '-'), title, s, 0, 0, true);

    private static TurnContextRequest Req(Guid? gc) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), TurnRole.Actor, "mention", [], gc?.ToString("D"));

    private static ObjectiveAnchorContextSource Source(TurnGcKind kind, AnchorOptions? o = null, params IntakeObjective[] objs) =>
        new(new Objs(objs), new Kinds(kind), o ?? new AnchorOptions());

    [Fact]
    public async Task Project_gc_gets_the_pin()
    {
        var items = await Source(TurnGcKind.Project, null, Obj("Ship the launcher")).ReadAsync(Req(Guid.NewGuid()), TestContext.Current.CancellationToken);
        var item = Assert.Single(items);
        Assert.Equal(ContextSection.TaskState, item.Section);
        Assert.Contains("Ship the launcher", item.Text);
    }

    [Fact]
    public async Task Other_gc_no_gc_and_disabled_get_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.Empty(await Source(TurnGcKind.Other, null, Obj("a b")).ReadAsync(Req(Guid.NewGuid()), ct));
        Assert.Empty(await Source(TurnGcKind.Project, null, Obj("a b")).ReadAsync(Req(null), ct));
        Assert.Empty(await Source(TurnGcKind.Project, new AnchorOptions { Enabled = false }, Obj("a b")).ReadAsync(Req(Guid.NewGuid()), ct));
    }

    [Fact]
    public async Task Planned_objectives_pin_only_when_none_active_and_done_never()
    {
        var ct = TestContext.Current.CancellationToken;
        var planned = await Source(TurnGcKind.Project, null, Obj("Later work", RoadmapStatus.Planned), Obj("Old work", RoadmapStatus.Done)).ReadAsync(Req(Guid.NewGuid()), ct);
        Assert.Contains("Later work", Assert.Single(planned).Text);
        Assert.DoesNotContain("Old work", planned[0].Text);
        Assert.Empty(await Source(TurnGcKind.Project, null, Obj("Old work", RoadmapStatus.Done)).ReadAsync(Req(Guid.NewGuid()), ct));
    }

    [Fact]
    public void Drift_needs_enough_words_and_no_overlap()
    {
        var terms = DriftDetector.Words("Ship the launcher");
        string[] off = ["let us talk about lunch options", "pizza versus noodles today", "weather looks lovely outside"];
        string[] on = ["the launcher installer is flaky", "pizza versus noodles today", "weather looks lovely outside"];
        Assert.True(DriftDetector.HasDrifted(off, terms, 3, 8));
        Assert.False(DriftDetector.HasDrifted(on, terms, 3, 8));
        Assert.False(DriftDetector.HasDrifted(["lunch", "ok"], terms, 3, 8));
        Assert.False(DriftDetector.HasDrifted(["ok", "yes", "sure"], terms, 3, 8));
    }
}
