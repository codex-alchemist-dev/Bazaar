using Cdax.Core;

namespace Bazaar.Server.SleepWake;

/// <summary>
/// Schedule tick and the operator-facing policy and schedule changes (doc 75 sections 5.3 and 5.12). A due row wakes its service
/// once, as <c>service:sleep-wake</c>, and moves to the next occurrence after now: a missed wake never replays. Every change is
/// published with the changer's <see cref="Principal"/>.
/// </summary>
public sealed class SleepScheduler(SleepCoordinator coordinator, ISleepScheduleStore store, TimeProvider clock, SleepWakeOptions options)
    : ISleepPolicyAdmin
{
    /// <inheritdoc />
    public async ValueTask<SetPolicyResult> SetPolicyAsync(string serviceId, SleepPolicy policy, Principal by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        var result = coordinator.TrySetPolicy(serviceId, policy);
        if (result == SetPolicyResult.Applied)
        {
            await coordinator.PublishPolicyChangedAsync(serviceId, by, $"policy={policy}", ct).ConfigureAwait(false);
        }

        return result;
    }

    /// <inheritdoc />
    public async ValueTask<SleepScheduleEntry> AddScheduleAsync(string serviceId, SleepScheduleKind kind, string spec, Principal by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        var status = coordinator.Status(serviceId);
        if (status.State == SleepState.NeverSleeps && status.Reason is not null && !status.Reason.StartsWith("no usable", StringComparison.Ordinal))
        {
            throw new ArgumentException($"'{serviceId}' never sleeps ({status.Reason}), so a wake schedule is meaningless.", nameof(serviceId));
        }

        if (!SleepSchedule.TryFirst(kind, spec, clock.GetUtcNow(), out var first, out var error))
        {
            throw new ArgumentException($"The schedule does not parse: {error}", nameof(spec));
        }

        var added = await store.AddAsync(new SleepScheduleEntry(0, serviceId, kind, spec, first, true, by), ct).ConfigureAwait(false);
        await coordinator.PublishPolicyChangedAsync(serviceId, by, $"schedule added: {kind} {spec}", ct).ConfigureAwait(false);
        await RefreshNextWakeAsync(serviceId, ct).ConfigureAwait(false);
        return added;
    }

    /// <inheritdoc />
    public async ValueTask RemoveScheduleAsync(long id, Principal by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        var row = (await store.ListAsync(ct).ConfigureAwait(false)).FirstOrDefault(r => r.Id == id);
        if (row is null)
        {
            return;
        }

        await store.RemoveAsync(id, ct).ConfigureAwait(false);
        await coordinator.PublishPolicyChangedAsync(row.ServiceId, by, "schedule removed", ct).ConfigureAwait(false);
        await RefreshNextWakeAsync(row.ServiceId, ct).ConfigureAwait(false);
    }

    /// <summary>Wakes every due row once and moves it to its next occurrence. Does nothing while sleep-wake is off.</summary>
    public async ValueTask TickAsync(CancellationToken ct)
    {
        if (!options.Enabled)
        {
            return;
        }

        var now = clock.GetUtcNow();
        foreach (var row in (await store.ListAsync(ct).ConfigureAwait(false)).Where(r => r.Enabled && r.NextWakeAt <= now))
        {
            // Advance first, so a wake that hangs or fails is not replayed on the next tick.
            var next = SleepSchedule.Next(row.Kind, row.Spec, now);
            await store.UpdateAsync(row with { NextWakeAt = next ?? row.NextWakeAt, Enabled = next is not null }, ct).ConfigureAwait(false);
            try
            {
                await coordinator.EnsureAwakeAsync(row.ServiceId, WakeReason.Schedule, SleepWakeSettingNames.Actor, ct).ConfigureAwait(false);
            }
            catch (WakeFailedException)
            {
                // Recorded and published by the coordinator. The schedule moves on.
            }

            await RefreshNextWakeAsync(row.ServiceId, ct).ConfigureAwait(false);
        }
    }

    private async ValueTask RefreshNextWakeAsync(string serviceId, CancellationToken ct)
    {
        var next = (await store.ListAsync(ct).ConfigureAwait(false))
            .Where(r => r.Enabled && string.Equals(r.ServiceId, serviceId, StringComparison.Ordinal))
            .Select(r => (DateTimeOffset?)r.NextWakeAt)
            .Min();
        coordinator.SetNextWake(serviceId, next);
    }
}
