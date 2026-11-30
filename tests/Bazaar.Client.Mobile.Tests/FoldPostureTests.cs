using Bazaar.Client.Mobile;
using Bazaar.Client.Posture;

namespace Bazaar.Client.Mobile.Tests;

public class FoldPostureTests
{
    [Fact]
    public void No_folding_feature_reads_as_flat_so_the_width_decides()
    {
        Assert.Equal(PostureState.Flat, FoldPosture.ToState(FoldSnapshot.NoFold));
    }

    [Theory]
    [InlineData(FoldState.Flat, true)]
    [InlineData(FoldState.Flat, false)]
    [InlineData(FoldState.HalfOpened, true)]
    [InlineData(FoldState.HalfOpened, false)]
    public void A_separating_feature_is_the_cover_screen_and_has_no_hinge(FoldState state, bool horizontal)
    {
        Assert.Equal(PostureState.Flat, FoldPosture.ToState(true, state, horizontal, hingeIsSeparating: true));
    }

    [Fact]
    public void Flat_inner_screen_reads_as_flat()
    {
        Assert.Equal(PostureState.Flat, FoldPosture.ToState(true, FoldState.Flat, false, false));
    }

    [Fact]
    public void Half_open_with_a_vertical_hinge_is_book()
    {
        Assert.Equal(DevicePosture.Book, FoldPosture.ToState(true, FoldState.HalfOpened, false, false).Posture);
    }

    [Fact]
    public void Half_open_with_a_horizontal_hinge_is_tabletop()
    {
        Assert.Equal(DevicePosture.Tabletop, FoldPosture.ToState(true, FoldState.HalfOpened, true, false).Posture);
    }

    [Fact]
    public void The_snapshot_overload_matches_the_four_argument_rules()
    {
        Assert.Equal(FoldPosture.ToState(true, FoldState.HalfOpened, true, false), FoldPosture.ToState(new FoldSnapshot(true, FoldState.HalfOpened, true, false)));
    }
}
