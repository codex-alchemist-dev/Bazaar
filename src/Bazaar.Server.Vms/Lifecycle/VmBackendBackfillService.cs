using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Vms.Lifecycle;

/// <summary>
/// The one-time VM backend backfill at host start. The vms component registers it as a hosted service, which the host starts after its startup
/// sequence, so it runs only after the lock is taken and the schema matches (migrations are applied). A failure fails the start: the backfill is not optional, and a start that
/// skipped it would leave NULL rows that the router refuses. Until it runs, a call on a NULL row fails closed, never misroutes.
/// </summary>
public sealed partial class VmBackendBackfillService(
    VmBackendBackfill backfill,
    string? legacyBackendKey,
    ILogger<VmBackendBackfillService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var report = await backfill.RunAsync(legacyBackendKey, cancellationToken).ConfigureAwait(false);
        if (report.Backend is { } backend)
        {
            LogBackfilled(logger, report.ImagesBackfilled, report.VmsBackfilled, backend, report.ImagesWithoutBackend, report.VmsWithoutBackend);
        }
        else
        {
            LogNoBackend(logger, report.ImagesWithoutBackend, report.VmsWithoutBackend);
        }
    }

    /// <summary>The backend the NULL rows are set to, or null when none is configured (the run then only counts them).</summary>
    public string? LegacyBackendKey => legacyBackendKey;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "VM backend backfill: set '{Backend}' on {Images} golden images and {Vms} VMs that had no backend key. Rows still without a key: {ImagesLeft} golden images, {VmsLeft} VMs.")]
    private static partial void LogBackfilled(ILogger logger, int images, int vms, string backend, int imagesLeft, int vmsLeft);

    [LoggerMessage(Level = LogLevel.Warning, Message = "VM backend backfill: no VM backend is configured, so nothing was set. {Images} golden images and {Vms} VMs stay without a backend key and fail closed.")]
    private static partial void LogNoBackend(ILogger logger, int images, int vms);
}
