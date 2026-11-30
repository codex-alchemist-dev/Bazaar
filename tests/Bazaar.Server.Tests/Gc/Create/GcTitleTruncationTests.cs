using Bazaar.Server.Gc.Postgres;
using Xunit;

namespace Bazaar.Server.Tests.Gc.Create;

public sealed class GcTitleTruncationTests
{
    [Fact]
    public void A_short_title_is_returned_unchanged()
    {
        Assert.Equal("Ops", GcCreateService.TruncateTitle("Ops"));
    }

    [Fact]
    public void A_title_cut_between_a_surrogate_pair_drops_the_lone_high_surrogate()
    {
        // The pair sits across the limit: its high half is the last kept unit.
        var title = new string('a', GcCreateService.MaxTitleLength - 1) + "\U0001F600";

        var cut = GcCreateService.TruncateTitle(title);

        Assert.Equal(GcCreateService.MaxTitleLength - 1, cut.Length);
        Assert.False(char.IsHighSurrogate(cut[^1]));
    }

    [Fact]
    public void A_title_of_exactly_the_limit_keeps_a_surrogate_pair_whole()
    {
        var title = new string('a', GcCreateService.MaxTitleLength - 2) + "\U0001F600";

        Assert.Equal(title, GcCreateService.TruncateTitle(title));
    }
}
