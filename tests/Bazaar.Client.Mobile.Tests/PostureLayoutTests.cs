using Bazaar.Client.Mobile;

namespace Bazaar.Client.Mobile.Tests;

public class PostureLayoutTests
{
    [Theory]
    [InlineData(360)]
    [MemberData(nameof(NarrowWidth))]
    public void Flat_and_narrow_is_the_folded_layout(double width)
    {
        Assert.Equal(LayoutVariant.Folded, PostureLayout.Select(Postures.Flat, HalfOpenLayoutPolicy.UnfoldedIfWide, width));
    }

    [Fact]
    public void Flat_and_wide_is_the_unfolded_layout()
    {
        Assert.Equal(LayoutVariant.Unfolded, PostureLayout.Select(Postures.Flat, HalfOpenLayoutPolicy.UnfoldedIfWide, 900));
    }

    [Fact]
    public void Half_open_is_unfolded_at_the_threshold_when_the_setting_allows_it()
    {
        Assert.Equal(LayoutVariant.Unfolded, PostureLayout.Select(Postures.HalfOpen, HalfOpenLayoutPolicy.UnfoldedIfWide, PostureLayout.MinUnfoldedWidthDp));
        Assert.Equal(LayoutVariant.Folded, PostureLayout.Select(Postures.HalfOpen, HalfOpenLayoutPolicy.UnfoldedIfWide, PostureLayout.MinUnfoldedWidthDp - 1));
    }

    [Fact]
    public void Half_open_stays_folded_when_the_setting_says_folded()
    {
        Assert.Equal(LayoutVariant.Folded, PostureLayout.Select(Postures.HalfOpen, HalfOpenLayoutPolicy.Folded, 1200));
        Assert.Equal(LayoutVariant.Folded, PostureLayout.Select(Postures.Book, HalfOpenLayoutPolicy.Folded, 1200));
    }

    public static IEnumerable<object[]> NarrowWidth()
    {
        yield return [PostureLayout.MinUnfoldedWidthDp - 1];
        yield return [400.0];
    }
}
