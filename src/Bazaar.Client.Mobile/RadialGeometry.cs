using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Mobile;

/// <summary>
/// Maps a finger position to a <see cref="RadialSlot"/> (doc 29, Radial and dictation). The centre is a disc, the sectors
/// share the ring around it, the first sector is centred straight up and the rest follow clockwise, and anything beyond
/// the outer radius is empty, so releasing there cancels.
/// </summary>
/// <remarks>
/// It also lays out the sector discs, so every sector is its own unobstructed target (doc 93, 48 dp targets; doc 101 section 6.1).
/// The ring radius follows from the disc size and the sector count: neighbouring discs stay at least <see cref="MinGapDp"/> apart, no
/// disc comes closer than that to the centre disc, and the whole menu stays inside the outer radius. When the discs cannot fit at the
/// asked size they shrink, never below <see cref="ThemeVisuals.PhoneMinTarget"/>. If even that does not fit (a very long sector list),
/// separate targets win: the ring grows past the asked outer radius and <see cref="OuterRadiusDp"/> grows with it, so a whole disc
/// stays a hit target. At the default sizes that happens past 15 sectors; up to there the menu stays 320 dp across.
/// </remarks>
public sealed class RadialGeometry
{
    /// <summary>The disc size the sectors get when they fit: wide enough for a two-line label such as "Start screen" at the body size.</summary>
    public const double PreferredSectorDiameterDp = 88;

    /// <summary>The least clear space between two sector discs, and between a sector disc and the centre disc.</summary>
    public const double MinGapDp = 8;

    private readonly IReadOnlyList<string> _sectorIds;

    /// <param name="sectorIds">The sectors, clockwise from straight up.</param>
    /// <param name="centreRadiusDp">The radius of the centre (dictation) disc.</param>
    /// <param name="outerRadiusDp">
    /// The radius the whole menu, discs included, should fit in. The default, 160, keeps the menu 320 dp across, inside the narrowest
    /// supported phone width of 360 dp.
    /// </param>
    /// <param name="sectorDiameterDp">The disc size to use when it fits; at least <see cref="ThemeVisuals.PhoneMinTarget"/>.</param>
    public RadialGeometry(
        IReadOnlyList<string> sectorIds,
        double centreRadiusDp = 48,
        double outerRadiusDp = 160,
        double sectorDiameterDp = PreferredSectorDiameterDp)
    {
        ArgumentNullException.ThrowIfNull(sectorIds);
        if (sectorIds.Count == 0)
        {
            throw new ArgumentException("A radial menu needs at least one sector.", nameof(sectorIds));
        }

        if (!double.IsFinite(centreRadiusDp) || !double.IsFinite(outerRadiusDp) || centreRadiusDp <= 0 || outerRadiusDp <= centreRadiusDp)
        {
            throw new ArgumentOutOfRangeException(nameof(outerRadiusDp), "The outer radius must be larger than the centre radius, which must be positive.");
        }

        if (!double.IsFinite(sectorDiameterDp) || sectorDiameterDp < ThemeVisuals.PhoneMinTarget)
        {
            throw new ArgumentOutOfRangeException(nameof(sectorDiameterDp), $"A sector disc must be at least {ThemeVisuals.PhoneMinTarget} dp across.");
        }

        _sectorIds = sectorIds;
        CentreRadiusDp = centreRadiusDp;
        SectorDiameterDp = FitDiameter(sectorIds.Count, centreRadiusDp, outerRadiusDp, sectorDiameterDp);
        RingRadiusDp = RingFor(sectorIds.Count, centreRadiusDp, SectorDiameterDp);
        OuterRadiusDp = Math.Max(outerRadiusDp, RingRadiusDp + (SectorDiameterDp / 2));
    }

    public double CentreRadiusDp { get; }

    /// <summary>The radius past which a release is empty; every sector disc lies inside it.</summary>
    public double OuterRadiusDp { get; }

    /// <summary>The diameter of each sector disc.</summary>
    public double SectorDiameterDp { get; }

    /// <summary>The distance from the menu origin to the centre of each sector disc.</summary>
    public double RingRadiusDp { get; }

    /// <summary>The slot under <paramref name="point"/> when the menu opened at <paramref name="origin"/>.</summary>
    public RadialSlot SlotAt(GesturePoint origin, GesturePoint point)
    {
        var dx = point.X - origin.X;
        var dy = point.Y - origin.Y;
        var distance = Math.Sqrt((dx * dx) + (dy * dy));
        if (distance <= CentreRadiusDp)
        {
            return RadialSlot.Centre;
        }

        if (distance > OuterRadiusDp)
        {
            return RadialSlot.Empty;
        }

        return RadialSlot.ForSector(_sectorIds[IndexOf(dx, dy)]);
    }

    /// <summary>The centre of a sector's disc, as an offset from the menu origin.</summary>
    public GesturePoint SectorCentre(int index)
    {
        var step = 2 * Math.PI / _sectorIds.Count;
        var angle = index * step;
        return new GesturePoint(RingRadiusDp * Math.Sin(angle), -RingRadiusDp * Math.Cos(angle));
    }

    // Half the angle between neighbouring sectors, as its sine: neighbours at ring radius R sit 2 R sin(pi / n) apart. One sector has
    // no neighbour, so only the centre disc bounds it.
    private static double HalfStepSine(int count) => count > 1 ? Math.Sin(Math.PI / count) : 0;

    // The smallest ring that keeps a disc of diameter d clear of its neighbours and of the centre disc.
    private static double RingFor(int count, double centreRadius, double diameter)
    {
        var clearOfCentre = centreRadius + MinGapDp + (diameter / 2);
        var sine = HalfStepSine(count);
        return sine > 0 ? Math.Max(clearOfCentre, (diameter + MinGapDp) / (2 * sine)) : clearOfCentre;
    }

    // The largest diameter, up to the one asked for, whose ring plus half a disc stays inside the outer radius, floored at the 48 dp
    // target. Both bounds solve ring(d) + d / 2 <= outer for d, one per term of RingFor. A shrunk disc is cut to whole dp, so layout
    // rounding moves the discs but does not also resize them into the gap.
    private static double FitDiameter(int count, double centreRadius, double outerRadius, double wanted)
    {
        var fit = Math.Min(wanted, outerRadius - centreRadius - MinGapDp);
        var sine = HalfStepSine(count);
        if (sine > 0)
        {
            fit = Math.Min(fit, ((2 * sine * outerRadius) - MinGapDp) / (1 + sine));
        }

        return fit < wanted ? Math.Max(Math.Floor(fit), ThemeVisuals.PhoneMinTarget) : wanted;
    }

    private int IndexOf(double dx, double dy)
    {
        var step = 2 * Math.PI / _sectorIds.Count;

        // Clockwise angle from straight up, shifted half a step so sector 0 is centred on the vertical.
        var angle = Math.Atan2(dx, -dy);
        if (angle < 0)
        {
            angle += 2 * Math.PI;
        }

        angle = (angle + (step / 2)) % (2 * Math.PI);
        return Math.Min((int)(angle / step), _sectorIds.Count - 1);
    }
}
