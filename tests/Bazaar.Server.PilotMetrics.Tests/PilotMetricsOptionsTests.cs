using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.PilotMetrics.Tests;

public sealed class PilotMetricsOptionsTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => $"Bazaar:PilotMetrics:{v.Key}", v => (string?)v.Value)).Build();

    [Fact]
    public void Defaults_are_safe()
    {
        var options = PilotMetricsOptions.Read(Config());

        Assert.Equal((14, 90, 2000), (options.DefaultWindowDays, options.MaxWindowDays, options.MaxVotes));
    }

    [Fact]
    public void Values_are_read()
    {
        var options = PilotMetricsOptions.Read(Config(("DefaultWindowDays", "7"), ("MaxWindowDays", "30"), ("MaxVotes", "50")));

        Assert.Equal((7, 30, 50), (options.DefaultWindowDays, options.MaxWindowDays, options.MaxVotes));
    }

    [Theory]
    [InlineData("DefaultWindowDays", "0")]
    [InlineData("DefaultWindowDays", "abc")]
    [InlineData("MaxWindowDays", "500")]
    [InlineData("MaxVotes", "0")]
    public void Invalid_values_are_refused(string key, string value)
    {
        Assert.Throws<InvalidOperationException>(() => PilotMetricsOptions.Read(Config((key, value))));
    }

    [Fact]
    public void A_default_longer_than_the_maximum_is_refused()
    {
        Assert.Throws<InvalidOperationException>(() => PilotMetricsOptions.Read(Config(("DefaultWindowDays", "60"), ("MaxWindowDays", "30"))));
    }
}
