using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler.Sources.Chaos.Tests;

public sealed class ChaosSourceTests
{
    private static readonly DateTimeOffset _t = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
    private static readonly SignalScope _scope = new("install", "self");

    private sealed class Feed(params ChaosFinding[] findings) : IChaosFindingFeed
    {
        public ValueTask<IReadOnlyList<ChaosFinding>> FindingsSinceAsync(DateTimeOffset since, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<ChaosFinding>>([.. findings.Where(f => f.At > since)]);
    }

    private static async Task<List<IssueSignal>> PollAsync(IChaosFindingFeed feed, bool enabled, DateTimeOffset since)
    {
        var source = new ChaosIssueSource(feed, Options.Create(new IssueFilerOptions { ChaosSourceEnabled = enabled }));
        var list = new List<IssueSignal>();
        await foreach (var s in source.PollAsync(since, TestContext.Current.CancellationToken))
        {
            list.Add(s);
        }

        return list;
    }

    [Fact]
    public void A_data_loss_finding_maps_to_a_fingerprint_by_finding_and_experiment()
    {
        var signal = ChaosIssues.ToSignal(new ChaosFinding(ChaosIssues.DataLoss, "kill_module", 40, true, _t), _scope);

        Assert.NotNull(signal);
        Assert.Equal("chaos:data_loss:kill_module", signal.Fingerprint);
        Assert.Equal("40", signal.Facts["score"]);
        Assert.Equal("true", signal.Facts["capped"]);
    }

    [Fact]
    public void Unknown_finding_kinds_and_blank_experiments_map_to_nothing()
    {
        Assert.Null(ChaosIssues.ToSignal(new ChaosFinding("other", "kill_module", null, false, _t), _scope));
        Assert.Null(ChaosIssues.ToSignal(new ChaosFinding(ChaosIssues.DataLoss, " ", null, false, _t), _scope));
    }

    [Fact]
    public async Task The_source_is_silent_until_enabled()
    {
        var feed = new Feed(new ChaosFinding(ChaosIssues.AbortTimeout, "pause_gateway", null, false, _t));

        Assert.Empty(await PollAsync(feed, enabled: false, _t.AddHours(-1)));
        Assert.Single(await PollAsync(feed, enabled: true, _t.AddHours(-1)));
    }

    [Fact]
    public async Task Only_findings_after_the_cursor_are_returned()
    {
        var feed = new Feed(new ChaosFinding(ChaosIssues.AbortTimeout, "pause_gateway", null, false, _t));

        Assert.Empty(await PollAsync(feed, enabled: true, _t));
    }

    [Fact]
    public void The_body_says_it_is_about_the_sandbox_and_carries_only_declared_facts()
    {
        var signal = ChaosIssues.ToSignal(new ChaosFinding(ChaosIssues.DataLoss, "corrupt_slot", 40, true, _t), _scope)!;
        var template = new ChaosFindingTemplate();

        Assert.All(signal.Facts.Keys, k => Assert.Contains(k, template.DeclaredFactKeys));
        var rendered = template.Render(signal, new GroupSummary(3, _t, _t, null, null), "test");
        Assert.Contains("sandbox", rendered.Body, StringComparison.Ordinal);
        Assert.Contains("not a claim about production", rendered.Body, StringComparison.Ordinal);
    }
}
