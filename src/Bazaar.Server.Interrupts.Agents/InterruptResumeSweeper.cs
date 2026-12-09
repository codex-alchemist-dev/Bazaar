using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Interrupts.Agents;

/// <summary>
/// Finds turns an interrupt suspended whose frame has ended and that were never re-entered, for example after a crash between the pop and
/// the resume, and resumes them (doc 24 section 3). Runs once at start and then every <see cref="InterruptAgentsOptions.ResumeSweepSeconds"/>.
/// </summary>
public sealed partial class InterruptResumeSweeper(InterruptTurnGate gate, InterruptAgentsOptions options, ILogger<InterruptResumeSweeper>? logger = null) : BackgroundService
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The interrupt resume sweep failed; it runs again at the next interval.")]
    private static partial void LogSweepFailed(ILogger logger, Exception exception);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var log = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<InterruptResumeSweeper>.Instance;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.ResumeSweepSeconds));
        do
        {
            try
            {
                await gate.ResumeDueAsync(null, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogSweepFailed(log, ex);
            }
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
