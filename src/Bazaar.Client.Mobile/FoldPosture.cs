using Bazaar.Client.Posture;

namespace Bazaar.Client.Mobile;

/// <summary>Fold state as the platform reports it (FoldingFeature.State on Android). Provisional, pending spike S13 (doc 29).</summary>
public enum FoldState
{
    Flat,
    HalfOpened,
}

/// <summary>
/// Raw fold data as the platform reports it (Jetpack WindowManager's FoldingFeature on Android). Pure data:
/// the head fills it in, and <see cref="FoldPosture.ToState(FoldSnapshot)"/> turns it into the shared <see cref="PostureState"/>.
/// </summary>
public sealed record FoldSnapshot(bool HasFoldingFeature, FoldState State, bool HingeIsHorizontal, bool HingeIsSeparating)
{
    /// <summary>A device with no fold: a flat window whose width decides the layout (doc 93, FlatPostureSource).</summary>
    public static FoldSnapshot NoFold { get; } = new(false, FoldState.Flat, false, false);
}

/// <summary>
/// Maps platform fold data to the one posture model in <c>Bazaar.Client.Posture.Abstractions</c> (doc 93). The phone does not keep
/// its own posture kind: it reads <see cref="PostureState"/> like every other head. Pure, so the Android head only reads the platform.
/// </summary>
/// <remarks>
/// Rules, in order:
/// 1. No folding feature: flat (no hinge), so the window width decides between the folded and unfolded layouts.
/// 2. A separating feature (the cover screen): no hinge either. The cover is narrow, so the width gives the folded layout.
/// 3. Flat: flat.
/// 4. Half-opened: book for a vertical hinge, tabletop for a horizontal one. The hinge bounds are not reported here yet, so the
///    hinge inset stays empty (known gap, spike S13).
/// </remarks>
public static class FoldPosture
{
    /// <summary>Maps one platform snapshot. Same rules as the four-argument overload.</summary>
    public static PostureState ToState(FoldSnapshot snapshot) =>
        ToState(snapshot.HasFoldingFeature, snapshot.State, snapshot.HingeIsHorizontal, snapshot.HingeIsSeparating);

    public static PostureState ToState(bool hasFoldingFeature, FoldState state, bool hingeIsHorizontal, bool hingeIsSeparating)
    {
        if (!hasFoldingFeature || hingeIsSeparating)
        {
            return PostureState.Flat;
        }

        return state switch
        {
            FoldState.Flat => PostureState.Flat,
            FoldState.HalfOpened => new PostureState(
                hingeIsHorizontal ? DevicePosture.Tabletop : DevicePosture.Book, null, HingeInset.None),
            _ => PostureState.Flat,
        };
    }
}
