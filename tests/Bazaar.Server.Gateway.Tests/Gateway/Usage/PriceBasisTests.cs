using Bazaar.Server.Gateway.Usage;

namespace Bazaar.Server.Tests.Gateway.Usage;

public class PriceBasisTests
{
    private static readonly DateOnly _today = new(2026, 12, 9);

    private static PriceEntry Entry(string? source, DateOnly? confirmed) =>
        new("p", "m", new DateOnly(2026, 1, 1), 1m, 2m, sourceUrl: source, confirmedOn: confirmed);

    [Fact]
    public void No_source_is_an_estimate()
    {
        Assert.Equal(new PriceBasisResult(PriceBasis.Estimate, "no source URL"), Entry(null, _today).BasisOn(_today, 30));
        Assert.Equal(new PriceBasisResult(PriceBasis.Estimate, "no source URL"), Entry(null, null).BasisOn(_today, 30));
    }

    [Fact]
    public void A_source_without_a_confirmed_date_is_an_estimate()
    {
        Assert.Equal(new PriceBasisResult(PriceBasis.Estimate, "no confirmed-on date"), Entry("https://e.test/p", null).BasisOn(_today, 30));
    }

    [Fact]
    public void A_future_confirmed_date_is_an_estimate()
    {
        Assert.Equal("confirmed-on date is in the future", Entry("https://e.test/p", _today.AddDays(1)).BasisOn(_today, 30).Reason);
    }

    [Fact]
    public void Verified_up_to_and_including_the_stale_limit_then_stale()
    {
        Assert.Equal(PriceBasis.Verified, Entry("https://e.test/p", _today).BasisOn(_today, 30).Basis);
        Assert.Equal(PriceBasis.Verified, Entry("https://e.test/p", _today.AddDays(-30)).BasisOn(_today, 30).Basis);

        var stale = Entry("https://e.test/p", _today.AddDays(-31)).BasisOn(_today, 30);

        Assert.Equal(PriceBasis.Estimate, stale.Basis);
        Assert.Equal("confirmed on 2026-11-08, stale after 30 days", stale.Reason);
    }

    [Theory]
    [InlineData("http://e.test/p")]
    [InlineData("/relative")]
    [InlineData("")]
    public void A_source_must_be_an_absolute_https_url(string source) =>
        Assert.Throws<ArgumentException>(() => Entry(source, _today));

    [Fact]
    public void Combine_is_verified_only_when_all_are_and_otherwise_keeps_the_first_reason()
    {
        var ok = new PriceBasisResult(PriceBasis.Verified, null);
        var a = new PriceBasisResult(PriceBasis.Estimate, "a");
        var b = new PriceBasisResult(PriceBasis.Estimate, "b");

        Assert.Equal(ok, PriceBasisResult.Combine([ok, ok]));
        Assert.Equal(a, PriceBasisResult.Combine([ok, a, b]));
        Assert.Equal(new PriceBasisResult(PriceBasis.Estimate, "no price rows"), PriceBasisResult.Combine([]));
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData("", 30)]
    [InlineData("7", 7)]
    public void Stale_days_parse_with_a_default(string? raw, int expected) => Assert.Equal(expected, PriceStaleDays.Parse(raw));

    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("abc")]
    [InlineData("1.5")]
    public void Invalid_stale_days_throw(string raw) => Assert.Throws<InvalidDataException>(() => PriceStaleDays.Parse(raw));
}
