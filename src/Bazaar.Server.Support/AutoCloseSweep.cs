using Bazaar.Server.Support.Abstractions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Support;

/// <summary>When the last auto-close sweep finished, for the <c>support.sweep.age</c> probe.</summary>
public sealed class SupportSweepState
{
    private long _lastTicks;

    public DateTimeOffset? LastSweepAt => Volatile.Read(ref _lastTicks) is var t and > 0 ? new DateTimeOffset(t, TimeSpan.Zero) : null;

    public void Record(DateTimeOffset at) => Volatile.Write(ref _lastTicks, at.UtcTicks);
}

/// <summary>
/// Closes tickets that have been <c>Resolved</c> for <c>support.auto_close_days</c> with no activity, as <c>system:support-autoclose</c>
/// (doc 77 section 9.8). A reply bumps the ticket's last activity and so restarts the window; only resolved tickets are touched.
/// </summary>
public sealed class AutoCloseSweep(
    ITicketStore store,
    SupportAudit audit,
    ISupportOptionsProvider options,
    SupportCounters counters,
    SupportSweepState state,
    TimeProvider clock,
    TicketService tickets)
{
    private const int _batchSize = 200;

    /// <summary>Runs one sweep and returns the number of tickets closed.</summary>
    public async ValueTask<int> RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var cutoff = now - TimeSpan.FromDays(Math.Clamp(options.Current.AutoCloseDays, 1, 90));
        var closed = 0;
        while (true)
        {
            var page = await store.ListAsync(new TicketFilter(Statuses: [TicketStatus.Resolved], UpdatedAtOrBefore: cutoff, Limit: _batchSize), ct).ConfigureAwait(false);
            var progress = 0;
            foreach (var ticket in page.Items)
            {
                await audit.AppendAsync(
                    SupportAuditKinds.AutoClose, TicketService.AutoClosePrincipal,
                    new Dictionary<string, string> { ["ticket"] = ticket.Id.Value, ["days"] = Math.Clamp(options.Current.AutoCloseDays, 1, 90).ToString(System.Globalization.CultureInfo.InvariantCulture) }, ct)
                    .ConfigureAwait(false);
                var next = ticket with { Status = TicketStatus.Closed, UpdatedAt = now };
                if (await store.TryReplaceAsync(ticket, next, ct).ConfigureAwait(false))
                {
                    progress++;
                    counters.Increment(SupportCounters.AutoClosed);
                    await tickets.EmitAsync(SupportEventKind.AutoClosed, next, TicketService.AutoClosePrincipal, ct).ConfigureAwait(false);
                }
            }

            closed += progress;
            if (page.Items.Count < _batchSize || progress == 0)
            {
                break;
            }
        }

        state.Record(clock.GetUtcNow());
        return closed;
    }
}

/// <summary>Runs <see cref="AutoCloseSweep"/> on a timer.</summary>
public sealed class AutoCloseSweepService(AutoCloseSweep sweep, TimeProvider clock) : BackgroundService
{
    /// <summary>Time between sweeps. Closing is by whole days, so a quarter hour is ample.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await TickAsync(stoppingToken).ConfigureAwait(false);
            try
            {
                await Task.Delay(Interval, clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>One sweep step. Public so a host scheduler or a test can drive it.</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        try
        {
            _ = await sweep.RunAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or TimeoutException)
        {
            // A failed sweep (for example the audit log being down) leaves tickets as they are; the sweep-age probe shows it.
        }
    }
}
