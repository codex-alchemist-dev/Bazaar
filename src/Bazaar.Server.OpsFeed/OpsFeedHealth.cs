using Bazaar.Client.Tui.Dashboard;
using Bazaar.Server.Kodo;
using Bazaar.Server.OpsFeed.Abstractions;
using Bazaar.Server.OpsPorts;
using Cdax.Kodo.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.OpsFeed;

/// <summary>
/// Turns Kodo's overall state into Fault and Recovery events, once per transition (doc 58 work package 4c). Leaving healthy is one Fault,
/// however the state moves between non-healthy states afterwards; returning to healthy is one Recovery. A state it cannot read changes nothing.
/// </summary>
internal sealed class KodoTransitionTracker
{
    private bool? _healthy;

    public OpsEvent? Observe(string? wireState, DateTimeOffset now)
    {
        if (!KodoUnobserved.TryDisplayOf(wireState, out var state) || state == KodoDisplayState.Unobserved)
        {
            return null;
        }

        var healthy = state == KodoDisplayState.Healthy;
        var previous = _healthy;
        _healthy = healthy;
        if (healthy == previous || (previous is null && healthy))
        {
            return null;
        }

        return healthy
            ? new OpsEvent(NewId(), now, OpsEventKind.Recovery, "Kodo is healthy again", Major: false)
            : new OpsEvent(NewId(), now, OpsEventKind.Fault, $"Kodo is {wireState!.Trim().ToLowerInvariant()}", Major: false);
    }

    internal static string NewId() => Guid.NewGuid().ToString("N");
}

/// <summary>
/// Writes the health events of the feed. At start: <c>Info</c> "server started", and <c>RestartWorked</c> when the marker file of the last
/// run is still there (that run was killed or crashed; a clean stop removes the marker). While running it polls Kodo through
/// <c>IKodoStatusSource</c> and appends Fault and Recovery. Every write failure is swallowed after one stderr line.
/// </summary>
public sealed class OpsFeedHealthService(
    OpsFeedOptions options,
    OpsPortsOptions ports,
    OpsEventFileWriter events,
    IServiceProvider services,
    TimeProvider time) : BackgroundService
{
    /// <summary>The marker file name in the ops data directory.</summary>
    public const string MarkerFileName = "ops-feed.running";

    private readonly FeedFailure _eventFailure = new("event");
    private readonly FeedFailure _markerFailure = new("marker");
    private readonly KodoTransitionTracker _tracker = new();

    private string MarkerPath => Path.Combine(ports.DataDirectory, MarkerFileName);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        var crashed = ReadAndWriteMarker();
        var now = time.GetUtcNow();
        if (crashed)
        {
            // Surviving a crash is one of the bigger wins of doc 58 section 3a (a green banner), so it is major.
            Append(new OpsEvent(KodoTransitionTracker.NewId(), now, OpsEventKind.RestartWorked, "Server restarted after the last run ended unexpectedly", Major: true));
        }

        Append(new OpsEvent(KodoTransitionTracker.NewId(), now, OpsEventKind.Info, "Server started", Major: false));
        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        RemoveMarker();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.KodoPollSeconds), time);
        try
        {
            do
            {
                Poll();
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>Reads Kodo once and appends the event the transition calls for, if any. Public so a test can step it.</summary>
    public void Poll()
    {
#pragma warning disable CA1031 // Reading Kodo must never end the poll loop.
        try
        {
            var source = services.GetService<IKodoStatusSource>();
            if (source is not { Enabled: true } || source.Latest is not { } snapshot)
            {
                return;
            }

            if (_tracker.Observe(snapshot.Status.State, time.GetUtcNow()) is { } evt)
            {
                Append(evt);
            }
        }
        catch (Exception)
        {
            // Skip this poll.
        }
#pragma warning restore CA1031
    }

    private void Append(OpsEvent evt)
    {
#pragma warning disable CA1031 // Swallowed after one stderr line.
        try
        {
            events.Append(evt);
            _eventFailure.Succeeded();
        }
        catch (Exception ex)
        {
            _eventFailure.Failed(ex);
        }
#pragma warning restore CA1031
    }

    /// <summary>True when the marker was already there (the last run did not stop cleanly). Then writes this run's marker.</summary>
    private bool ReadAndWriteMarker()
    {
#pragma warning disable CA1031
        try
        {
            Directory.CreateDirectory(ports.DataDirectory);
            var existed = File.Exists(MarkerPath);
            File.WriteAllText(MarkerPath, time.GetUtcNow().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            _markerFailure.Succeeded();
            return existed;
        }
        catch (Exception ex)
        {
            _markerFailure.Failed(ex);
            return false;
        }
#pragma warning restore CA1031
    }

    private void RemoveMarker()
    {
#pragma warning disable CA1031
        try
        {
            File.Delete(MarkerPath);
        }
        catch (Exception ex)
        {
            _markerFailure.Failed(ex);
        }
#pragma warning restore CA1031
    }
}
