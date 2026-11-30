using Avalonia.Threading;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Kodo.Wire;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Kodo.Panes;

/// <summary>
/// Registers the Kodo monitor panes: Status and Fleet (doc 46 section 2, "a monitor pane in every client"). Both read the one
/// <see cref="KodoStreamSession"/> the head owns. With no stream feed attached the session has nothing, so the panes say
/// <c>unobserved</c> rather than healthy (doc 46 section 8.3); a head that has the Kodo stream feeds the same session.
/// </summary>
public sealed class KodoPaneModule(
    KodoStreamSession session,
    IKodoPermissions permissions,
    TimeProvider time,
    Func<KodoStreamSession, IDisposable?>? startFeed = null,
    KodoControlClient? controls = null) : IPaneModule, IDisposable
{
    private readonly Lock _gate = new();
    private IDisposable? _feed;
    private bool _feedStarted;

    /// <summary>A module with a fresh session, the view-only permissions and the system clock.</summary>
    public KodoPaneModule()
        : this(new KodoStreamSession(TimeProvider.System), new KodoViewOnlyPermissions(), TimeProvider.System, DefaultFeed, KodoControlClient.ForCurrentServer())
    {
    }

    public string Id => "kodo";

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
    private static KodoStatusView KeepFresh(KodoStatusView view, KodoStreamSession session)
    {
        void OnChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(view.Refresh);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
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

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);

        registry.Register(PaneKinds.KodoStatus, _ =>
        {
            EnsureFeed();
            var model = new KodoStatusPaneViewModel(Session, permissions);
            var pane = new KodoStatusPane(model);
            if (controls is not null)
            {
                model.ControlRequested += (_, control) => _ = RunControlAsync(pane, control);
            }

            return pane;
        });
        registry.RegisterView<KodoStatusPane>(pane =>
        {
            var view = KeepFresh(new KodoStatusView(pane.Model), pane.Model.Session);
            pane.OutcomeChanged += (_, _) =>
            {
                view.Outcome = pane.ControlOutcome;
                view.Refresh();
            };
            return view;
        });
        registry.Register(PaneKinds.KodoFleet, _ => new KodoFleetPane(new KodoFleetPaneViewModel(time, permissions)));
        registry.RegisterView<KodoFleetPane>(pane => new KodoFleetView(pane.Model));
    }
}

/// <summary>The Kodo monitor client module: the pane modules a head composes (doc 46 section 14).</summary>
public static class KodoPanes
{
    /// <summary>The Kodo Status and Fleet panes, in one module.</summary>
    public static IReadOnlyList<IPaneModule> Modules { get; } = [new KodoPaneModule()];
}
