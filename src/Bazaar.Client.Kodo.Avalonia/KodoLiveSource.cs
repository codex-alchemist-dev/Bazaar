using Avalonia.Threading;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Kodo.Wire;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Kodo;

/// <summary>
/// The live side of the Kodo monitor panes (doc 46 section 2, "a monitor pane in every client"). Both panes read the one
/// <see cref="KodoStreamSession"/> it owns. With no stream feed attached the session has nothing, so the panes say
/// <c>unobserved</c> rather than healthy (doc 46 section 8.3); a head that has the Kodo stream feeds the same session.
/// </summary>
public sealed class KodoLiveSource(
    KodoStreamSession session,
    IKodoPermissions permissions,
    TimeProvider time,
    Func<KodoStreamSession, IDisposable?>? startFeed = null,
    KodoControlClient? controls = null) : IDisposable
{
    private readonly Lock _gate = new();
    private IDisposable? _feed;
    private bool _feedStarted;

    /// <summary>A module with a fresh session, the view-only permissions and the system clock.</summary>
    public KodoLiveSource()
        : this(new KodoStreamSession(TimeProvider.System), new KodoViewOnlyPermissions(), TimeProvider.System, DefaultFeed, KodoControlClient.ForCurrentServer())
    {
    }

    /// <summary>The source the shipped modules share, created on first use.</summary>
    public static KodoLiveSource Shared => _shared.Value;

    private static readonly Lazy<KodoLiveSource> _shared = new(() => new KodoLiveSource());

    /// <summary>The default feed: the server in effect for this head (<see cref="ClientServer.Current"/>), over its own socket client.</summary>
    private static IDisposable? DefaultFeed(KodoStreamSession session) =>
        KodoWireFeed.Start(session, ClientServer.Current, OperatingSystem.IsAndroid() ? "android" : OperatingSystem.IsWindows() ? "windows" : "linux");

    /// <summary>Starts the stream feed once, the first time a Kodo pane is opened, so a head that never opens one makes no connection.</summary>
    private void EnsureFeed()
    {
        lock (_gate)
        {
            if (_feedStarted || startFeed is null)
            {
                return;
            }

            _feedStarted = true;
            _feed = startFeed(Session);
        }
    }

    /// <summary>
    /// Redraws the Status view when the session changes and on a timer, both on the UI thread, so a silent stream turns into
    /// <c>unobserved</c> without an event (the view's owner contract). Detaches when the view leaves the tree.
    /// </summary>
    internal static KodoStatusView KeepFresh(KodoStatusView view, KodoStreamSession session)
    {
        void OnChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(view.Refresh);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) }; // not motion: the refresh that turns a silent stream unobserved
        timer.Tick += (_, _) => view.Refresh();
        view.AttachedToVisualTree += (_, _) =>
        {
            session.Changed += OnChanged;
            timer.Start();
        };
        view.DetachedFromVisualTree += (_, _) =>
        {
            session.Changed -= OnChanged;
            timer.Stop();
        };
        return view;
    }

    private async Task RunControlAsync(KodoStatusPane pane, KodoControl control)
    {
        KodoControlResult result = await controls!.SendAsync(control, CancellationToken.None).ConfigureAwait(false);
        pane.ControlOutcome = result.Accepted ? $"{KodoStatusMapper.Label(control)}: {result.Message}" : $"{KodoStatusMapper.Label(control)} was not run: {result.Message}";
        Dispatcher.UIThread.Post(pane.RaiseOutcomeChanged);
    }

    /// <summary>A Status view model over the shared session, starting the stream feed on first use.</summary>
    public KodoStatusPaneViewModel CreateStatusModel()
    {
        EnsureFeed();
        return new KodoStatusPaneViewModel(Session, permissions);
    }

    /// <summary>A Fleet view model under the same permissions.</summary>
    public KodoFleetPaneViewModel CreateFleetModel() => new(time, permissions);

    /// <summary>Routes a control the viewer asks for on <paramref name="pane"/> to the server and keeps the answer on the pane.</summary>
    public void Attach(KodoStatusPane pane)
    {
        ArgumentNullException.ThrowIfNull(pane);
        if (controls is not null && pane.Model is { } model)
        {
            model.ControlRequested += (_, control) => _ = RunControlAsync(pane, control);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            _feed?.Dispose();
            _feed = null;
        }
    }

    /// <summary>The stream session both panes read; a head feeds it from the Kodo stream.</summary>
    public KodoStreamSession Session { get; } = session ?? throw new ArgumentNullException(nameof(session));
}

