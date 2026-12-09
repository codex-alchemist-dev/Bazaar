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

        context.Services.Register(client);
        return new Handle(client, context.Services);
    }

    private sealed class Handle(OfflineSyncClient client, ClientServiceRegistry services) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            services.Unregister(client);
            client.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
