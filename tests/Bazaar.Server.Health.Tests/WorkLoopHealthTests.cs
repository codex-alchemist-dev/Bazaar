using Bazaar.Server.WorkLoop.Health.Postgres;

namespace Bazaar.Server.Health.Tests;

public class WorkLoopHealthTests
{
    [Theory]
    [InlineData(null, WardAttribution.None)]
    [InlineData("", WardAttribution.None)]
    [InlineData("None", WardAttribution.None)]
    [InlineData("nonsense", WardAttribution.None)]
    [InlineData("99", WardAttribution.None)]
    [InlineData("OpenCards", WardAttribution.OpenCards)]
    [InlineData(" opencards ", WardAttribution.OpenCards)]
    public void Ward_attribution_defaults_to_none_for_anything_it_does_not_know(string? value, WardAttribution expected) =>
        Assert.Equal(expected, WardAttributionParser.Parse(value));

    [Fact]
    public async Task A_host_without_a_database_feeds_nothing()
    {
        var facts = await new WorkLoopHealthFactSource(null, WardAttribution.OpenCards)
            .ReadAsync("alpha", new DateOnly(2026, 11, 22), TestContext.Current.CancellationToken);
        Assert.Empty(facts.CardsDone);
        Assert.Empty(facts.WardAdmissions);
        Assert.Empty(await new WorkLoopHealthProjectSource(null).ListProjectsAsync(TestContext.Current.CancellationToken));
    }
}
