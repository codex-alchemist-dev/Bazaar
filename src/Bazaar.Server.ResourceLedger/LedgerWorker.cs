using Bazaar.Server.HardwareProbe;
using Cdax.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.ResourceLedger;

/// <summary>Reads a setting, falling back to the key's default when the value cannot be read.</summary>
internal static class LedgerSettingReader
{
    public static async Task<T> ReadAsync<T>(ISettingStore? settings, SettingKey<T> key, CancellationToken ct)
    {
        if (settings is null)
        {
            return key.Default;
        }

        try
        {
            return await settings.GetAsync(key, string.Empty, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidSettingValueException or InvalidOperationException)
        {
            return key.Default;
        }
    }
}

/// <summary>
/// The ledger's background work (doc 74 sections 6.3, 6.4 and 8): at start it marks leases unconfirmed and reconciles them, applies the
/// pool capacities from the hardware profile, and runs the capability checks; then it sweeps expired leases, re-applies capacities and
/// re-runs the checks on their interval. It needs a ledger module to act on: with none registered it only runs the capability checks.
/// A failed pass is logged and retried; it never stops the host.
/// </summary>
public sealed class LedgerWorker(
    CapabilityService capability,
    DiagnosticTuningSource tuning,
    IResourceLedgerAdmin? admin = null,
    IHardwareProfileReader? profiles = null,
    ISettingStore? settings = null,
    IEnumerable<IResourceReconciler>? reconcilers = null,
    TimeProvider? clock = null,
    ILogger<LedgerWorker>? logger = null) : BackgroundService
{
    /// <summary>Time between sweeps.</summary>
    internal static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly IReadOnlyList<IResourceReconciler> _reconcilers = [.. reconcilers ?? []];

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RunStartAsync(stoppingToken).ConfigureAwait(false);
        var lastCheck = _clock.GetUtcNow();
        var lastCapacity = lastCheck;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(SweepInterval, _clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            var now = _clock.GetUtcNow();
            await GuardedAsync("sweep", async ct =>
            {
                if (admin is not null)
                {
                    _ = await admin.SweepAsync(ct).ConfigureAwait(false);
                }
            }, stoppingToken).ConfigureAwait(false);

            if (now - lastCapacity >= TimeSpan.FromMinutes(1))
            {
                lastCapacity = now;
                await GuardedAsync("capacity", ApplyCapacitiesAsync, stoppingToken).ConfigureAwait(false);
                await GuardedAsync("tuning", ct => tuning.RefreshAsync(settings, ct), stoppingToken).ConfigureAwait(false);
            }

            var hours = await LedgerSettingReader.ReadAsync(settings, LedgerSettings.CapabilityCheckIntervalHours, stoppingToken).ConfigureAwait(false);
            if (hours > 0 && now - lastCheck >= TimeSpan.FromHours(hours))
            {
                lastCheck = now;
                await GuardedAsync("capability", async ct => _ = await capability.RunAsync(ct).ConfigureAwait(false), stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task RunStartAsync(CancellationToken ct)
    {
        await GuardedAsync("tuning", c => tuning.RefreshAsync(settings, c), ct).ConfigureAwait(false);
        await GuardedAsync("capacity", ApplyCapacitiesAsync, ct).ConfigureAwait(false);
        await GuardedAsync("reconcile", async c =>
        {
            if (admin is not null)
            {
                await admin.BeginRestartReconcileAsync(c).ConfigureAwait(false);
                _ = await admin.ReconcileAsync(_reconcilers, c).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);

        // The start check is always on (capability.check_on_start is not loosenable).
        await GuardedAsync("capability", async c => _ = await capability.RunAsync(c).ConfigureAwait(false), ct).ConfigureAwait(false);
    }

    private async Task ApplyCapacitiesAsync(CancellationToken ct)
    {
        if (admin is null)
        {
            return;
        }

        var profile = profiles is null ? null : await profiles.CurrentAsync(IHardwareProfileReader.ServerDeviceId, ct).ConfigureAwait(false);
        var pinsText = await LedgerSettingReader.ReadAsync(settings, LedgerSettings.StaticCapacity, ct).ConfigureAwait(false);
        var (pins, error) = LedgerSettings.ParseStaticCapacity(pinsText);
        var extra = new Dictionary<ResourceKind, long>();
        foreach (var kind in Enum.GetValues<ResourceKind>())
        {
            extra[kind] = await LedgerSettingReader.ReadAsync(settings, LedgerSettings.HeadroomKeyOf(kind), ct).ConfigureAwait(false);
        }

        var inputs = new CapacityInputs
        {
            VcpuOvercommit = await LedgerSettingReader.ReadAsync(settings, LedgerSettings.VcpuOvercommit, ct).ConfigureAwait(false),
            ExtraHeadroom = extra,
            Pins = error is null ? pins : new Dictionary<PoolId, long>(),
        };
        await admin.ApplyCapacitiesAsync(LedgerAudit.SystemActor, CapacityPlanner.Plan(profile, inputs), ct).ConfigureAwait(false);
    }

    private async Task GuardedAsync(string what, Func<CancellationToken, Task> action, CancellationToken ct)
    {
        try
        {
            await action(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (logger is not null)
            {
                LedgerLog.PassFailed(logger, what, ex);
            }
        }
    }
}

internal static partial class LedgerLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Ledger {Pass} pass failed; it will be retried.")]
    public static partial void PassFailed(ILogger logger, string pass, Exception exception);
}
