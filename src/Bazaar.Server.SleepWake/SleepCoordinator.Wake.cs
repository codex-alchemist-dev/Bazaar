using Cdax.Core;

namespace Bazaar.Server.SleepWake;

public sealed partial class SleepCoordinator
{
    /// <inheritdoc />
    public async ValueTask EnsureAwakeAsync(string serviceId, WakeReason reason, Principal by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(serviceId);
        ArgumentNullException.ThrowIfNull(by);
        if (!_services.TryGetValue(serviceId, out var rt))
        {
            return; // No profile: the service never sleeps, so it is already awake.
        }

        while (true)
        {
            Task wait;
            var start = false;
            var draining = false;
            lock (rt.Gate)
            {
                switch (rt.State)
                {
                    case SleepState.Running or SleepState.NeverSleeps:
                        return;
                    case SleepState.Draining:
                        wait = rt.SleepTcs!.Task;
                        draining = true;
                        break;
                    case SleepState.Waking:
                        wait = rt.WakeTcs!.Task;
                        break;
                    default:
                        Refuse(rt, reason);
                        rt.State = SleepState.Waking;
                        rt.WakeTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        wait = rt.WakeTcs.Task;
                        start = true;
                        break;
                }
            }

            if (start)
            {
                // The wake runs on its own: one caller giving up must not abandon the start the others wait on.
                _ = Task.Run(() => RunWakeAsync(rt, reason, by), CancellationToken.None);
            }

            await wait.WaitAsync(ct).ConfigureAwait(false);
            if (!draining)
            {
                return;
            }
        }
    }

    /// <summary>Throws when this wake may not start. Called with the gate held.</summary>
    private void Refuse(ServiceRuntime rt, WakeReason reason)
    {
        var id = rt.Profile.ServiceId;
        if (rt.Policy == SleepPolicy.ScheduledOnly && reason is WakeReason.Request or WakeReason.Dependency or WakeReason.Event)
        {
            throw new WakeFailedException(id, $"'{id}' wakes only on a schedule or by hand (scheduled_only).");
        }

        if (rt.State == SleepState.Failed && rt.FailedAttempts > _options.WakeRetryMax && reason != WakeReason.Manual)
        {
            throw new WakeFailedException(id, $"'{id}' failed to wake {rt.FailedAttempts} times; a force wake is needed.");
        }
    }

    /// <inheritdoc />
    public async ValueTask ForceWakeAsync(string serviceId, Principal by, string reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (_services.TryGetValue(serviceId, out var rt))
        {
            lock (rt.Gate)
            {
                rt.FailedAttempts = 0;
            }
        }

        await PublishAsync(new SleepWakeEvent(SleepWakeEventKinds.ForceWake, serviceId, null, "manual", by, _clock.GetUtcNow(), reason), ct).ConfigureAwait(false);
        await EnsureAwakeAsync(serviceId, WakeReason.Manual, by, ct).ConfigureAwait(false);
    }

    private async Task RunWakeAsync(ServiceRuntime rt, WakeReason reason, Principal by)
    {
        var id = rt.Profile.ServiceId;
        var started = _clock.GetTimestamp();
        var trigger = reason.ToString().ToLowerInvariant();
        var ct = CancellationToken.None;
        TaskCompletionSource tcs;
        lock (rt.Gate)
        {
            tcs = rt.WakeTcs!;
        }

        try
        {
            await RecordAsync(rt, SleepState.Sleeping, SleepState.Waking, trigger, by, null, ct).ConfigureAwait(false);
            await WakeDependenciesAsync(id, by).ConfigureAwait(false);
            await StartAndWaitAsync(rt).ConfigureAwait(false);

            var now = _clock.GetUtcNow();
            bool pinNow;
            lock (rt.Gate)
            {
                rt.State = SleepState.Running;
                rt.Reason = null;
                rt.FailedAttempts = 0;
                rt.LastActivityAt = now;
                rt.Wakes.Enqueue(now);
                pinNow = WakesInWindow(rt, now) > _options.MaxWakesPerHour && !rt.PinAnnounced;
                rt.PinAnnounced |= pinNow;
                rt.WakeTcs = null;
            }

            ResumeWatchdog(id);
            var elapsed = _clock.GetElapsedTime(started);
            await RecordAsync(rt, SleepState.Waking, SleepState.Running, trigger, by, elapsed, ct).ConfigureAwait(false);
            await PublishAsync(new SleepWakeEvent(SleepWakeEventKinds.Woke, id, null, trigger, by, now, null, (int)elapsed.TotalMilliseconds), ct).ConfigureAwait(false);
            if (pinNow)
            {
                // Wake storm (doc 75 section 5.3): from here the service is pinned awake until the hour's wakes age out. Never silent.
                await PublishAsync(
                    new SleepWakeEvent(SleepWakeEventKinds.PinnedAwake, id, null, trigger, SleepWakeSettingNames.Actor, now, $"more than {_options.MaxWakesPerHour} wakes in an hour"), ct)
                    .ConfigureAwait(false);
            }

            tcs.TrySetResult();
        }
        catch (Exception ex)
        {
            var cause = ex is WakeFailedException ? ex.Message : ex is TimeoutException ? $"'{id}' did not become ready within {_options.WakeTimeoutSeconds} s." : $"'{id}' failed to start: {ex.GetType().Name}.";
            await TryStopAsync(rt).ConfigureAwait(false);
            lock (rt.Gate)
            {
                rt.State = SleepState.Failed;
                rt.Reason = cause;
                rt.FailedAttempts++;
                rt.WakeTcs = null;
            }

            ResumeWatchdog(id);
            await RecordAsync(rt, SleepState.Waking, SleepState.Failed, trigger, by, _clock.GetElapsedTime(started), ct).ConfigureAwait(false);
            await PublishAsync(new SleepWakeEvent(SleepWakeEventKinds.WakeFailed, id, null, trigger, SleepWakeSettingNames.Actor, _clock.GetUtcNow(), cause), ct).ConfigureAwait(false);
            tcs.TrySetException(new WakeFailedException(id, cause, ex));
        }
    }

    /// <summary>Wakes sleeping hard dependencies first, in the graph's order. One that fails to wake leaves this service Failed with the cause named.</summary>
    private async Task WakeDependenciesAsync(string serviceId, Principal by)
    {
        if (_dependencies is null)
        {
            return;
        }

        foreach (var dependency in _dependencies.HardDependenciesOf(serviceId))
        {
            try
            {
                await EnsureAwakeAsync(dependency, WakeReason.Dependency, by, CancellationToken.None).ConfigureAwait(false);
            }
            catch (WakeFailedException ex)
            {
                throw new WakeFailedException(serviceId, $"hard dependency '{dependency}' failed to wake: {ex.Message}", ex);
            }
        }
    }

    private async Task StartAndWaitAsync(ServiceRuntime rt)
    {
        var sleepable = rt.Sleepable!;
        using var cts = new CancellationTokenSource();
        try
        {
            await StartThenPollAsync(sleepable, cts.Token).WaitAsync(_options.WakeTimeout, _clock, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }
    }

    private async Task StartThenPollAsync(ISleepable sleepable, CancellationToken ct)
    {
        await sleepable.StartAsync(null, ct).ConfigureAwait(false);
        while (!await sleepable.IsReadyAsync(ct).ConfigureAwait(false))
        {
            await Task.Delay(_options.WakePollInterval, _clock, ct).ConfigureAwait(false);
        }
    }

    private async Task TryStopAsync(ServiceRuntime rt)
    {
        try
        {
            await Bounded(token => rt.Sleepable!.StopAsync(token), _options.DrainTimeout, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Best effort: the wake already failed, and the failure is what gets reported.
        }
    }
}
