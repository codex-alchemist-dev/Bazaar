using Bazaar.Wire.Abstractions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Wire.Connection;

/// <summary>
/// Starts every installed listener that runs its own accept loop (<c>quic</c>, <c>webtransport</c>) and passes each connection it
/// accepts to the connection layer (doc 90 section 1). A listener the platform cannot run, or that fails to start, drops out
/// of negotiation and is logged; the rest keep serving.
/// </summary>
internal sealed partial class WireTransportListenerHost(
    IEnumerable<IWireTransportListener> listeners,
    IWireConnectionHandoff handoff,
    ILogger<WireTransportListenerHost> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var loops = new List<Task>();
        foreach (var listener in listeners.OfType<IAcceptingWireTransportListener>())
        {
            if (!listener.IsSupported)
            {
                LogUnsupported(log, listener.Transport);
                continue;
            }

            try
            {
                await listener.StartAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is NotSupportedException or PlatformNotSupportedException or InvalidOperationException or IOException or System.Net.Sockets.SocketException)
            {
                LogStartFailed(log, ex, listener.Transport);
                continue;
            }

            loops.Add(AcceptLoopAsync(listener, stoppingToken));
        }

        await Task.WhenAll(loops).ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(IAcceptingWireTransportListener listener, CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var connection in listener.Accepted.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                _ = RunAsync(connection, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            await listener.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task RunAsync(Bazaar.Wire.Abstractions.IWireConnection connection, CancellationToken stoppingToken)
    {
        try
        {
            await handoff.HandleUnauthenticatedAsync(connection, null, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            LogConnectionFailed(log, ex, connection.Profile.Transport);
        }
        finally
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Wire transport {Transport} is not supported on this platform and drops out of negotiation.")]
    private static partial void LogUnsupported(ILogger log, string transport);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wire transport {Transport} failed to start and drops out of negotiation.")]
    private static partial void LogStartFailed(ILogger log, Exception ex, string transport);

    [LoggerMessage(Level = LogLevel.Error, Message = "A {Transport} connection failed.")]
    private static partial void LogConnectionFailed(ILogger log, Exception ex, string transport);
}
