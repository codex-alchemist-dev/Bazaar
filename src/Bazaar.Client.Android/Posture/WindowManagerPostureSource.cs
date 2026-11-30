using Android.App;
using AndroidX.Window.Layout;
using Bazaar.Client.Mobile;
using Bazaar.Client.Posture;

namespace Bazaar.Client.Android.Posture;

/// <summary>
/// Android posture source over Jetpack WindowManager (doc 29, WP2). It reads the activity's folding feature, passes the
/// platform values to <see cref="FoldPosture.ToState(FoldSnapshot)"/> and raises <see cref="Changed"/> only on real changes. It is the
/// Android implementation of the one shared <see cref="IPostureSource"/> (doc 93). Provisional, pending spike S13.
/// </summary>
/// <remarks>
/// Binding note: Xamarin.AndroidX.Window 1.5.1.3 has no Activity, Executor and Consumer listener on
/// <c>WindowInfoTracker</c>. That listener lives in androidx.window:window-java, which is not bound. The bound reads are
/// <c>IWindowInfoTracker.GetCurrentWindowLayoutInfo(Context)</c> (synchronous) and the Kotlin Flow <c>WindowLayoutInfo(Activity)</c>,
/// so this source reads on demand through <see cref="Refresh"/> instead of subscribing. The head must call it from the
/// activity's configuration-change callback. Whether that delivers every fold change is an open question for spike S13.
/// </remarks>
public sealed class WindowManagerPostureSource : IPostureSource
{
    private readonly IWindowInfoTracker _tracker;
    private Activity? _activity;

    /// <summary>Creates the source for one activity. Call on the UI thread.</summary>
    public WindowManagerPostureSource(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        _activity = activity;
        _tracker = WindowInfoTracker.GetOrCreate(activity);
        Current = FoldPosture.ToState(ReadSnapshot(_tracker, activity));
    }

    /// <inheritdoc />
    public PostureState Current { get; private set; }

    /// <inheritdoc />
    public event EventHandler<PostureState>? Changed;

    /// <summary>
    /// Reads the fold state again and raises <see cref="Changed"/> if it changed. Call on the UI thread, for example from the
    /// activity's <c>OnConfigurationChanged</c>. Nothing is raised when the posture is the same as before.
    /// </summary>
    public void Refresh()
    {
        var activity = _activity ?? throw new ObjectDisposedException(nameof(WindowManagerPostureSource));
        var next = FoldPosture.ToState(ReadSnapshot(_tracker, activity));
        if (next == Current)
        {
            return;
        }

        Current = next;
        Changed?.Invoke(this, next);
    }

    public void Dispose()
    {
        // No platform listener is registered, so there is nothing to unregister. The activity is released.
        _activity = null;
        Changed = null;
    }

    /// <summary>Translates the platform layout into the pure snapshot. No folding feature gives <see cref="FoldSnapshot.NoFold"/>.</summary>
    private static FoldSnapshot ReadSnapshot(IWindowInfoTracker tracker, Activity activity)
    {
        var info = tracker.GetCurrentWindowLayoutInfo(activity);
        foreach (var feature in info.DisplayFeatures)
        {
            if (feature is IFoldingFeature folding)
            {
                var halfOpened = Equals(folding.State, FoldingFeatureState.HalfOpened);
                var horizontal = Equals(folding.Orientation, FoldingFeatureOrientation.Horizontal);
                return new FoldSnapshot(
                    HasFoldingFeature: true,
                    State: halfOpened ? FoldState.HalfOpened : FoldState.Flat,
                    HingeIsHorizontal: horizontal,
                    HingeIsSeparating: folding.IsSeparating);
            }
        }

        return FoldSnapshot.NoFold;
    }
}
