using Bazaar.Client.Posture;

namespace Bazaar.Client.Mobile;

/// <summary>
/// Connects the shared <see cref="IPostureSource"/> (doc 93) to a <see cref="PhoneShell"/>. It applies the current posture at once and
/// again on every change, so the shell switches variants locally with no round trip (doc 29, WP3). The width comes
/// from the head, because the layout rule depends on it.
/// </summary>
public sealed class PostureShellBinder : IDisposable
{
    private readonly IPostureSource _source;
    private readonly PhoneShell _shell;
    private readonly Func<double> _widthDp;
    private readonly HalfOpenLayoutPolicy _halfOpen;

    public PostureShellBinder(IPostureSource source, PhoneShell shell, Func<double> widthDp, HalfOpenLayoutPolicy halfOpen)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _widthDp = widthDp ?? throw new ArgumentNullException(nameof(widthDp));
        _halfOpen = halfOpen;

        Apply(source.Current);
        _source.Changed += OnChanged;
    }

    /// <summary>The variant the shell shows after the most recent posture.</summary>
    public LayoutVariant Layout { get; private set; }

    public void Dispose() => _source.Changed -= OnChanged;

    /// <summary>Applies one posture. Public so a head can re-apply after a width change, such as a window resize.</summary>
    public void Apply(PostureState posture) =>
        Layout = _shell.ApplyPosture(posture, _halfOpen, _widthDp());

    private void OnChanged(object? sender, PostureState posture) => Apply(posture);
}
