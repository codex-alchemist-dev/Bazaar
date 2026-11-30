using Cdax.Core;

namespace Bazaar.Server.SleepWake;

public sealed partial class SleepCoordinator
{
    /// <inheritdoc />
    public async ValueTask SleepNowAsync(string serviceId, Principal by, string reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (!_options.Enabled)
        {
            throw new SleepRefusedException(serviceId, "sleep-wake is disabled; the operator has not opted in.");
        }

        if (!_services.TryGetValue(serviceId, out var rt))
        {
            throw new SleepRefusedException(serviceId, "no sleep profile is registered, so the service never sleeps.");
        }

        var refusal = await TrySleepAsync(rt, by, "manual", ct, reason).ConfigureAwait(false);
        if (refusal is not null)
        {
            throw new SleepRefusedException(serviceId, refusal);
        }
    }

    /// <summary>
    /// One pass of the idle check (doc 75 section 5.3): sleeps every service that is idle, allowed, unvetoed and not pinned awake,
    /// brings back services that were blocked only for want of an activation path, refreshes the path probe of sleeping services and
    /// announces a wake storm. Does nothing while <c>sleepwake.enabled</c> is off.
    /// </summary>
    public async ValueTask TickAsync(CancellationToken ct)
    {
        try
        {
            if (!_options.Enabled)
            {
                return;
            }

            foreach (var rt in _services.Values.OrderBy(r => r.Profile.ServiceId, StringComparer.Ordinal))
            {
                await TickOneAsync(rt, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _lastTickTicks, _clock.GetUtcNow().UtcTicks);
        }
    }

    private async ValueTask TickOneAsync(ServiceRuntime rt, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        SleepState state;
        bool blocked;
        bool idle;
        bool pinned;
        lock (rt.Gate)
        {
            state = rt.State;
            blocked = rt.ActivationBlocked;
            pinned = WakesInWindow(rt, now) > _options.MaxWakesPerHour;
            idle = rt.Policy != SleepPolicy.Never && now - rt.LastActivityAt >= rt.IdleTimeout;
            if (!pinned)
            {
                rt.PinAnnounced = false;
            }
        }

        if (state == SleepState.Sleeping)
        {
            rt.PathIntact = await ActivationIntactAsync(rt, ct).ConfigureAwait(false);
        }
        else if (state == SleepState.NeverSleeps && blocked && await EnsureActivationAsync(rt, ct).ConfigureAwait(false))
        {
            lock (rt.Gate)
            {
                rt.State = SleepState.Running;
                rt.ActivationBlocked = false;
                rt.Reason = null;
            }
        }
        else if (state == SleepState.Running && idle && !pinned)
        {
            _ = await TrySleepAsync(rt, SleepWakeSettingNames.Actor, "idle", ct).ConfigureAwait(false);
        }
    }

    /// <summary>Returns null when the service slept, otherwise the reason it did not. <paramref name="reason"/> is the manual caller's stated reason, written to the audit entry.</summary>
    private async Task<string?> TrySleepAsync(ServiceRuntime rt, Principal actor, string trigger, CancellationToken ct, string? reason = null)
    {
        var id = rt.Profile.ServiceId;
        lock (rt.Gate)
        {
            if (rt.State != SleepState.Running)
            {
                return $"the service is {rt.State}, not Running.";
            }

            if (rt.Policy == SleepPolicy.Never)
            {
                return "its policy is never.";
            }
        }

        if (!await EnsureActivationAsync(rt, ct).ConfigureAwait(false))
        {
            lock (rt.Gate)
            {
                rt.State = SleepState.NeverSleeps;
                rt.ActivationBlocked = true;
                rt.Reason = "no usable activation provider";
            }

            return "no usable activation provider, so a sleeping service could not be woken.";
        }

        var veto = await FindVetoAsync(id, ct).ConfigureAwait(false);
        if (veto is not null)
        {
            bool first;
            lock (rt.Gate)
            {
                first = !string.Equals(rt.LastVeto, veto, StringComparison.Ordinal);
                rt.LastVeto = veto;
            }

            if (first)
            {
                await RecordAsync(rt, SleepState.Running, SleepState.Running, "guard_veto", actor, null, ct).ConfigureAwait(false);
            }

            return $"vetoed: {veto}";
        }

        TaskCompletionSource tcs;
        lock (rt.Gate)
        {
            if (rt.State != SleepState.Running)
            {
                return $"the service is {rt.State}, not Running.";
            }

            rt.State = SleepState.Draining;
            rt.LastVeto = null;
            rt.SleepTcs = tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        var started = _clock.GetTimestamp();
        try
        {
            await RecordAsync(rt, SleepState.Running, SleepState.Draining, trigger, actor, null, ct).ConfigureAwait(false);
            SuspendWatchdog(id, "sleep");
            var timeout = rt.Profile.DrainTimeout > TimeSpan.Zero ? rt.Profile.DrainTimeout : _options.DrainTimeout;
            var sleepable = rt.Sleepable!;

            // A drain that runs out of time is not a failure: the service is stopped anyway (doc 75 section 5.3).
            try
            {
                await Bounded(token => sleepable.DrainAsync(token), timeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }

            await Bounded(token => sleepable.StopAsync(token), timeout, ct).ConfigureAwait(false);
            lock (rt.Gate)
            {
                rt.State = SleepState.Sleeping;
                rt.Reason = null;
            }

            var elapsed = _clock.GetElapsedTime(started);
            await RecordAsync(rt, SleepState.Draining, SleepState.Sleeping, trigger, actor, elapsed, ct).ConfigureAwait(false);
            await PublishAsync(
                new SleepWakeEvent(SleepWakeEventKinds.Slept, id, null, trigger, actor, _clock.GetUtcNow(), reason, (int)elapsed.TotalMilliseconds), ct)
                .ConfigureAwait(false);
            return null;
        }
        catch (Exception ex)
        {
            // A stop that hangs or throws leaves the service in an unknown state: Failed, visible, and watched again.
            lock (rt.Gate)
            {
                rt.State = SleepState.Failed;
                rt.Reason = ex is TimeoutException ? "stop timed out" : "stop failed";
            }

            ResumeWatchdog(id);
            await RecordAsync(rt, SleepState.Draining, SleepState.Failed, trigger, actor, null, CancellationToken.None).ConfigureAwait(false);
            await PublishAsync(
                new SleepWakeEvent(SleepWakeEventKinds.StopFailed, id, null, trigger, SleepWakeSettingNames.Actor, _clock.GetUtcNow(), rt.Reason), CancellationToken.None)
                .ConfigureAwait(false);
            if (ex is OperationCanceledException && ct.IsCancellationRequested)
            {
                throw;
            }

            return rt.Reason;
        }
        finally
        {
            lock (rt.Gate)
            {
                rt.SleepTcs = null;
            }

            tcs.TrySetResult();
        }
    }

    private async Task<string?> FindVetoAsync(string serviceId, CancellationToken ct)
    {
        foreach (var guard in _guards)
        {
            if (!string.Equals(guard.ServiceId, serviceId, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                if (await guard.CheckAsync(ct).ConfigureAwait(false) is { } veto)
                {
                    return veto.Reason;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // A guard that cannot answer is an objection: sleeping mid-work is the worse error.
                return "a guard could not answer";
            }
        }

        return null;
    }

    /// <summary>Runs <paramref name="step"/> with a deadline on the injected clock. A step that ignores its token is still abandoned at the deadline.</summary>
    private async Task Bounded(Func<CancellationToken, ValueTask> step, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            await step(cts.Token).AsTask().WaitAsync(timeout, _clock, ct).ConfigureAwait(false);
        }
        finally
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Picks the first activation mode with a usable provider and installs it once. False when none is usable.</summary>
    private async Task<bool> EnsureActivationAsync(ServiceRuntime rt, CancellationToken ct)
    {
        var modes = rt.Profile.Activation.Count == 0 ? [ActivationMode.None] : rt.Profile.Activation;
        foreach (var mode in modes)
        {
            if (mode == ActivationMode.None)
            {
                rt.Mode = mode;
                return true;
            }

            var provider = _providers.FirstOrDefault(p => p.Mode == mode);
            if (provider is null || !(await provider.ProbeAsync(ct).ConfigureAwait(false)).Usable)
            {
                continue;
            }

            var spec = _endpoints?.SpecFor(rt.Profile.ServiceId);
            if (spec is null)
            {
                continue;
            }

            if (!rt.Installed || rt.Mode != mode)
            {
                await provider.InstallAsync(spec, ct).ConfigureAwait(false);
                rt.Installed = true;
            }

            rt.Mode = mode;
            return true;
        }

        return false;
    }

    private async Task<bool> ActivationIntactAsync(ServiceRuntime rt, CancellationToken ct)
    {
        if (rt.Mode == ActivationMode.None)
        {
            return true;
        }

        var provider = _providers.FirstOrDefault(p => p.Mode == rt.Mode);
        return provider is not null && (await provider.ProbeAsync(ct).ConfigureAwait(false)).Usable;
    }
}
