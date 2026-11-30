using Bazaar.Client.Mobile;
using Bazaar.Client.Posture;

namespace Bazaar.Client.Mobile.Tests;

/// <summary>
/// Test double for the one shared <see cref="IPostureSource"/> (doc 93). Tests push fold snapshots, which go through
/// <see cref="FoldPosture.ToState(FoldSnapshot)"/> the same way the Android source maps them, and raise <see cref="Changed"/> only on real changes.
/// </summary>
public sealed class TestPostureSource(FoldSnapshot? initial = null) : IPostureSource, IDisposable
{
    private bool _disposed;

    public PostureState Current { get; private set; } = FoldPosture.ToState(initial ?? FoldSnapshot.NoFold);

    public event EventHandler<PostureState>? Changed;

    /// <summary>Feeds a platform snapshot, as the head would after a fold, unfold or hinge change.</summary>
    public void Push(FoldSnapshot snapshot)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var next = FoldPosture.ToState(snapshot);
        if (next == Current)
        {
            return;
        }

        Current = next;
        Changed?.Invoke(this, next);
    }

    public void Dispose()
    {
        _disposed = true;
        Changed = null;
    }
}

/// <summary>Named postures for the phone shell tests.</summary>
public static class Postures
{
    public static PostureState Flat { get; } = PostureState.Flat;

    public static PostureState HalfOpen { get; } = new(DevicePosture.HalfOpen, null, HingeInset.None);

    public static PostureState Book { get; } = new(DevicePosture.Book, null, HingeInset.None);
}
