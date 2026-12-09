using System.Net.NetworkInformation;
using Bazaar.Client.Abstractions.Services;
using Bazaar.Client.OfflineSync.PlatformKeys.Dpapi;

namespace Bazaar.Client.OfflineSync.Service;

/// <summary>
/// The client offline sync stack as a service module (docs/design/56-offline-sync-module.md section 6 and section 9; PROPOSED). Once the
/// device is signed in it opens the encrypted queue under <c>offline-sync</c> in the head's data folder, with the platform key
/// wrapper and the file anchor, and publishes the <see cref="OfflineSyncClient"/> through the registry. It holds no pane and no
/// head-specific code. Without a device id it does not start and is offered the next start.
/// </summary>
public sealed class OfflineSyncServiceModule : IClientServiceModule
{
    /// <summary>The module id.</summary>
    public const string ModuleId = "offline-sync";

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public async ValueTask<IAsyncDisposable?> StartAsync(ClientServiceContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (await context.ResolveDeviceId(cancellationToken).ConfigureAwait(false) is not { } deviceId || deviceId == Guid.Empty)
        {
            return null;
        }

        var directory = Path.Combine(context.DataDirectory, "offline-sync");
        Directory.CreateDirectory(directory);
        var keys = PlatformOfflineKeyProtectors.ForPlatform(Path.Combine(directory, "queue.key"));
        var anchors = new FileOfflineQueueAnchorStore(Path.Combine(directory, "queue.anchor"), deviceId, keys);
        OfflineSyncClient client;
        try
        {
            client = OfflineSyncClientFactory.Create(context.CreateHttpClient(), context.Credential, Path.Combine(directory, "queue"), keys, anchors, deviceId);
        }
        catch (OfflineQueueLockedException)
        {
            context.Log("Bazaar: the offline queue is open in another process; offline sync stays off in this one.");
            return null;
        }

        // Replay runs on its own (doc 56 section 6; PROPOSED): at start, after a queued write, when the network comes back, and on a
        // jittered schedule with backoff. The scheduler is published too, so a head can Poke it when its own wire reconnects.
        var scheduler = new OfflineReplayScheduler(client.SyncAsync, OfflineReplayOptions.FromSettings(context.Setting), context.Log);
        client.WriteQueued += scheduler.Poke;
        var onNetwork = new NetworkAvailabilityChangedEventHandler((_, e) =>
        {
            if (e.IsAvailable)
            {
                scheduler.Poke();
            }
        });
        TryWatchNetwork(onNetwork, add: true, context);
        context.Services.Register(client);
        context.Services.Register(scheduler);
        scheduler.Start();
        return new Handle(client, scheduler, onNetwork, context);
    }

    private static void TryWatchNetwork(NetworkAvailabilityChangedEventHandler handler, bool add, ClientServiceContext context)
    {
        try
        {
            if (add)
            {
                NetworkChange.NetworkAvailabilityChanged += handler;
            }
            else
            {
                NetworkChange.NetworkAvailabilityChanged -= handler;
            }
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or NetworkInformationException)
        {
            // No network change events on this platform: the schedule alone drives replay.
            context.Log("Bazaar: network change events are not available; offline replay relies on its schedule.");
        }
    }

    private sealed class Handle(OfflineSyncClient client, OfflineReplayScheduler scheduler, NetworkAvailabilityChangedEventHandler onNetwork, ClientServiceContext context) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            TryWatchNetwork(onNetwork, add: false, context);
            client.WriteQueued -= scheduler.Poke;
            context.Services.Unregister(scheduler);
            context.Services.Unregister(client);
            await scheduler.DisposeAsync().ConfigureAwait(false);
            client.Dispose();
        }
    }
}
