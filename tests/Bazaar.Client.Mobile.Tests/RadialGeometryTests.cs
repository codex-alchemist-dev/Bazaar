using Bazaar.Client.Mobile;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Mobile.Tests;

public class RadialGeometryTests
{
    private static readonly GesturePoint _origin = new(200, 300);
    private static readonly string[] _four = ["Up", "Right", "Down", "Left"];

    [Fact]
    public void Inside_the_centre_disc_is_the_centre_and_far_outside_is_empty()
    {
        var g = new RadialGeometry(_four, centreRadiusDp: 40, outerRadiusDp: 150);

        Assert.Equal(RadialSlotKind.Centre, g.SlotAt(_origin, new(210, 310)).Kind);
        Assert.Equal(RadialSlotKind.Empty, g.SlotAt(_origin, new(200, 100)).Kind);
    }

    [Theory]
    [InlineData(200, 220, "Up")]
    [InlineData(280, 300, "Right")]
    [InlineData(200, 380, "Down")]
    [InlineData(120, 300, "Left")]
    public void Sectors_run_clockwise_from_straight_up(double x, double y, string expected)
    {
        var g = new RadialGeometry(_four, centreRadiusDp: 40, outerRadiusDp: 150);

        var slot = g.SlotAt(_origin, new(x, y));

        Assert.Equal(RadialSlotKind.Sector, slot.Kind);
        Assert.Equal(expected, slot.SectorId);
    }

    [Fact]
    public void Seven_sectors_each_get_a_share_of_the_ring_and_wrap_at_the_top()
    {
        var ids = AndroidSettings.DefaultRadialSectors;
        var g = new RadialGeometry(ids);

        var seen = new HashSet<string>();
        for (var i = 0; i < ids.Count; i++)
        {
            var c = g.SectorCentre(i);
            var slot = g.SlotAt(_origin, new(_origin.X + c.X, _origin.Y + c.Y));
            Assert.Equal(ids[i], slot.SectorId);
            seen.Add(slot.SectorId!);
        }

        Assert.Equal(ids.Count, seen.Count);
        // Just left of straight up still belongs to the first sector.
        Assert.Equal(ids[0], g.SlotAt(_origin, new(190, 170)).SectorId);
    }

    [Fact]
    public void Bad_geometry_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new RadialGeometry([]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RadialGeometry(_four, 100, 50));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RadialGeometry(_four, 0, 50));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RadialGeometry(_four, sectorDiameterDp: ThemeVisuals.PhoneMinTarget - 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RadialGeometry(_four, sectorDiameterDp: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RadialGeometry(_four, outerRadiusDp: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RadialGeometry(_four, outerRadiusDp: double.PositiveInfinity));
    }

    private static double Distance(GesturePoint a, GesturePoint b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    // Every sector disc is clear of its neighbours and of the centre disc by the gap, at least 48 dp across, and inside the outer radius.
    private static void AssertSeparateTargets(RadialGeometry g, int count)
    {
        const double tolerance = 1e-9;
        Assert.True(g.SectorDiameterDp >= ThemeVisuals.PhoneMinTarget, $"The discs are {g.SectorDiameterDp:0.#} dp, under 48 dp.");
        var centre = new GesturePoint(0, 0);
        for (var i = 0; i < count; i++)
        {
            var c = g.SectorCentre(i);
            var clearOfCentre = Distance(c, centre) - g.CentreRadiusDp - (g.SectorDiameterDp / 2);
            Assert.True(clearOfCentre >= RadialGeometry.MinGapDp - tolerance, $"Sector {i} is {clearOfCentre:0.#} dp from the centre disc.");
            Assert.True(Distance(c, centre) + (g.SectorDiameterDp / 2) <= g.OuterRadiusDp + tolerance, $"Sector {i} pokes past the outer radius.");
            for (var j = i + 1; j < count; j++)
            {
                var clear = Distance(c, g.SectorCentre(j)) - g.SectorDiameterDp;
                Assert.True(clear >= RadialGeometry.MinGapDp - tolerance, $"Sectors {i} and {j} are {clear:0.#} dp apart.");
            }
        }
    }

    [Fact]
    public void The_default_seven_discs_are_separate_full_size_targets_that_fit_a_360_dp_screen()
    {
        var ids = AndroidSettings.DefaultRadialSectors;
        var g = new RadialGeometry(ids);

        AssertSeparateTargets(g, ids.Count);
        Assert.Equal(RadialGeometry.PreferredSectorDiameterDp, g.SectorDiameterDp);
        Assert.True(2 * g.OuterRadiusDp <= 360, $"The menu is {2 * g.OuterRadiusDp:0} dp across, wider than a 360 dp screen.");
    }

    [Fact]
    public void A_long_sector_list_shrinks_the_discs_to_fit_but_never_under_48_dp()
    {
        var twelve = Enumerable.Range(0, 12).Select(i => $"S{i}").ToArray();
        var g = new RadialGeometry(twelve);

        AssertSeparateTargets(g, twelve.Length);
        Assert.True(g.SectorDiameterDp < RadialGeometry.PreferredSectorDiameterDp);
        Assert.Equal(160, g.OuterRadiusDp);
    }

    [Fact]
    public void Separate_targets_win_over_the_outer_radius_when_even_48_dp_discs_cannot_fit()
    {
        var twenty = Enumerable.Range(0, 20).Select(i => $"S{i}").ToArray();
        var g = new RadialGeometry(twenty);

        AssertSeparateTargets(g, twenty.Length);
        Assert.Equal(ThemeVisuals.PhoneMinTarget, g.SectorDiameterDp);
        Assert.True(g.OuterRadiusDp > 160);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(12)]
    public void Every_point_of_a_sector_disc_selects_that_sector(int count)
    {
        var ids = Enumerable.Range(0, count).Select(i => $"S{i}").ToArray();
        var g = new RadialGeometry(ids);

        // A finger anywhere on a drawn disc, out to a hair inside its rim, opens that disc's sector and nothing else.
        var r = (g.SectorDiameterDp / 2) - 0.01;
        for (var i = 0; i < count; i++)
        {
            var c = g.SectorCentre(i);
            for (var k = 0; k < 16; k++)
            {
                var a = k * Math.PI / 8;
                var slot = g.SlotAt(_origin, new(_origin.X + c.X + (r * Math.Cos(a)), _origin.Y + c.Y + (r * Math.Sin(a))));
                Assert.Equal(ids[i], slot.SectorId);
            }
        }
    }

    [Fact]
    public void The_geometry_feeds_the_radial_state_machine_end_to_end()
    {
        var g = new RadialGeometry(_four, 40, 150);
        var menu = new RadialMenu(_four);
        menu.Press();

        menu.MoveTo(g.SlotAt(_origin, new(280, 300)));
        var outcome = menu.Release();

        Assert.Equal(RadialOutcome.OpenSector, outcome);
    }
}
