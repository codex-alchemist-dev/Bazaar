using Bazaar.Client.Tui.Tests;
using Bazaar.Server.WebAdmin;

namespace Bazaar.Client.Tui.Dashboard.Tests;

public class OpenAlertsTests
{
    private sealed class FakeAlerts(params OpsAlert[] alerts) : IOpsAlertSource
    {
        public bool Throw { get; set; }

        public Task<IReadOnlyList<OpsAlert>> ReadOpenAsync(int limit, CancellationToken ct = default) =>
            Throw ? Task.FromException<IReadOnlyList<OpsAlert>>(new InvalidOperationException("no table")) : Task.FromResult<IReadOnlyList<OpsAlert>>(alerts);
    }

    private static OpsAlert Alert(string id, string name, int rank, int top = 3, string kind = "kodo.state") =>
        new(id, name.ToLowerInvariant(), name, rank, top, kind, Samples.Now.AddMinutes(-rank));

    private static HealthOverview Build(params OpsAlert[] alerts) =>
        HealthOverviewBuilder.Build(Samples.Status(), new AdminKodoView(null, [], []), [], Samples.Now, TimeZoneInfo.Utc, alerts);

    [Theory]
    [InlineData(1, 3, OpsSeverity.Ok)]
    [InlineData(2, 3, OpsSeverity.Minor)]
    [InlineData(3, 3, OpsSeverity.Serious)]
    [InlineData(1, 2, OpsSeverity.Ok)]
    [InlineData(2, 2, OpsSeverity.Serious)]
    [InlineData(3, 5, OpsSeverity.Minor)]
    [InlineData(5, 5, OpsSeverity.Serious)]
    public void Tier_colour_follows_rank_not_name(int rank, int top, OpsSeverity expected) =>
        Assert.Equal(expected, AlertTierSeverity.FromRank(rank, top));

    [Fact]
    public void Open_alerts_show_most_urgent_first_with_the_tier_word_and_no_colour_when_colour_is_off()
    {
        var overview = Build(Alert("a", "Green", 1), Alert("b", "Red", 3), Alert("c", "Yellow", 2));

        var lines = HealthOverviewRenderer.Render(overview, Samples.Context());

        var heading = lines.ToList().FindIndex(l => l.Contains("Open alerts"));
        Assert.True(heading >= 0);
        Assert.Contains("[Red]", lines[heading + 1]);
        Assert.Contains("[Yellow]", lines[heading + 2]);
        Assert.Contains("[Green]", lines[heading + 3]);
        Assert.DoesNotContain(lines, l => l.Contains('\u001b'));
        Assert.True(lines.Count <= 24);
    }

    [Fact]
    public void Tier_colour_is_added_to_the_word_never_instead_of_it()
    {
        var overview = Build(Alert("a", "Green", 1), Alert("b", "Red", 3), Alert("c", "Yellow", 2));

        var lines = HealthOverviewRenderer.Render(overview, Samples.Context(color: true));

        var red = lines.Single(l => l.Contains("[Red]"));
        var yellow = lines.Single(l => l.Contains("[Yellow]"));
        var green = lines.Single(l => l.Contains("[Green]"));
        Assert.Contains("\u001b[31m", red);
        Assert.Contains("\u001b[33m", yellow);
        Assert.Contains("\u001b[32m", green);
    }

    [Fact]
    public void No_open_alerts_draws_no_section()
    {
        var lines = HealthOverviewRenderer.Render(Build(), Samples.Context());

        Assert.DoesNotContain(lines, l => l.Contains("Open alerts"));
    }

    [Fact]
    public void Many_alerts_give_way_to_a_more_line_and_never_overflow()
    {
        var overview = Build([.. Enumerable.Range(0, 40).Select(i => Alert("a" + i, "Red", 3, kind: "kodo.state" + i))]);

        var lines = HealthOverviewRenderer.Render(overview, Samples.Context());

        Assert.True(lines.Count <= 24);
        Assert.Contains(lines, l => l.Contains("more alerts"));
    }

    [Fact]
    public void An_untrusted_tier_name_cannot_inject_control_characters()
    {
        var overview = Build(Alert("a", "Re\u001b[2Jd", 3, kind: "bad\u001b]0;x\a"));

        var lines = HealthOverviewRenderer.Render(overview, Samples.Context());

        Assert.DoesNotContain(lines, l => l.Contains('\u001b') || l.Contains('\a'));
    }

    [Fact]
    public async Task The_shell_shows_open_alerts_and_survives_a_port_that_fails_or_is_missing()
    {
        var clock = new FakeClock(Samples.Now);
        var signIn = new OpsSignIn(new FakeOwnerGate(Samples.Owner), new FakeRedeemer("CODE", Samples.Owner), new FakeSessions(), new FakeAuthorizer(true), new RecordingAudit(), clock);

        async Task<IReadOnlyList<string>> Render(IOpsAlertSource? source)
        {
            var ports = new OpsPorts(Status: new FakeStatus(Samples.Status()), Kodo: new FakeKodo(), Events: new FakeEvents(), OpenAlerts: source);
            var shell = new DashboardShell(new ScriptedTerminal(supportsKeys: true), ports, signIn, TuiStyle.Plain, clock, TimeZoneInfo.Utc);
            return (await shell.RenderAsync(TestContext.Current.CancellationToken)).Lines;
        }

        Assert.Contains(await Render(new FakeAlerts(Alert("a", "Red", 3))), l => l.Contains("[Red] kodo.state"));
        var failing = await Render(new FakeAlerts { Throw = true });
        var absent = await Render(null);
        Assert.DoesNotContain(failing, l => l.Contains("Open alerts"));
        Assert.DoesNotContain(absent, l => l.Contains("Open alerts"));
        Assert.Contains(absent, l => l.Contains("Nothing needs attention."));
    }
}
