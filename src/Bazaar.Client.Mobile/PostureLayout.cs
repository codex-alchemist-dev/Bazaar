using Bazaar.Client.Posture;

namespace Bazaar.Client.Mobile;

/// <summary>Which server-sent layout variant the phone shows. The phone picks one; it never computes layout (doc 29, C27).</summary>
public enum LayoutVariant
{
    Folded,
    Unfolded,
}

/// <summary>Setting <c>android.half_open_layout</c>.</summary>
public enum HalfOpenLayoutPolicy
{
    UnfoldedIfWide,
    Folded,
}

public static class PostureLayout
{
    /// <summary>Narrowest width, in device-independent pixels, that can show the unfolded layout.</summary>
    public const double MinUnfoldedWidthDp = 600;

    /// <summary>
    /// Flat and wide enough is the unfolded layout. Half open (book, tabletop or the generic half-open reading) is unfolded only when the
    /// setting allows it and the width allows it. Everything else is the folded layout.
    /// </summary>
    public static LayoutVariant Select(PostureState posture, HalfOpenLayoutPolicy halfOpen, double widthDp) =>
        posture.Posture switch
        {
            DevicePosture.Flat when widthDp >= MinUnfoldedWidthDp => LayoutVariant.Unfolded,
            DevicePosture.Book or DevicePosture.Tabletop or DevicePosture.HalfOpen
                when halfOpen == HalfOpenLayoutPolicy.UnfoldedIfWide && widthDp >= MinUnfoldedWidthDp
                => LayoutVariant.Unfolded,
            _ => LayoutVariant.Folded,
        };
}
