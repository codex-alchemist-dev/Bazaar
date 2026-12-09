using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Wire.Connection;

/// <summary>
/// Closes every live socket with 1001 "going away" as soon as the host begins to stop. A socket is a request that never ends by
/// itself, so the server's graceful stop would wait for each one until the host's shutdown timeout and then abort it (the peer saw
/// 1006 and the stop overran its budget). Clients reconnect with backoff and resume from their cursors. Transports refuse new
/// connections while <see cref="IHostApplicationLifetime.ApplicationStopping"/> is cancelled.
/// </summary>
internal sealed class WireShutdownCloser(WireConnectionRegistry registry, IHostApplicationLifetime lifetime) : IHostedService
{
    internal const int GoingAwayCloseCode = 1001;

    private CancellationTokenRegistration _registration;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _registration = lifetime.ApplicationStopping.Register(() => _ = registry.CloseAllAsync(GoingAwayCloseCode, "server stopping").AsTask());
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _registration.Dispose();
        return Task.CompletedTask;
    }
}
