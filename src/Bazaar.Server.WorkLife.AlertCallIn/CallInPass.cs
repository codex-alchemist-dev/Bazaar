namespace Bazaar.Server.WorkLife.AlertCallIn;

/// <summary>What one pass did.</summary>
public sealed record CallInPassResult(int CalledIn, int Released, int Skipped);

/// <summary>
/// One pass of the red-alert call-in (docs/design/09, "Red-alert call-in" [PROPOSED]). Releases first, then looks for red alerts whose
/// raise count reached the threshold inside the window with nobody answering. The agent that owns the subject is called in; when it is
/// on VACATION its cover is, and when neither can be, a note says so and nothing wakes. Each alert calls in at most
/// <see cref="CallInOptions.MaxAgents"/> agents once (the wake's dedupe key is the alert id).
/// </summary>
public sealed class CallInPass(ICallInWorld world, CallInRegistry registry, CallInOptions options, TimeProvider time)
{
    /// <summary>Runs one pass.</summary>
    public async Task<CallInPassResult> RunAsync(CancellationToken ct)
    {
        var released = await ReleaseAsync(ct).ConfigureAwait(false);
        int calledIn = 0, skipped = 0;
        var now = time.GetUtcNow();
        var since = now - TimeSpan.FromMinutes(options.WindowMinutes);
        var alerts = await world.ListRedAlertsAsync(ct).ConfigureAwait(false);
        registry.PruneSkips(alerts.Where(a => a.Open).Select(a => a.AlertId).ToHashSet());
        foreach (var alert in alerts)
        {
            if (!alert.Open || registry.Has(alert.AlertId) || Excluded(alert.Kind)
                || alert.RaiseTimes.Count(t => t >= since) < options.Repeats)
            {
                continue;
            }

            switch (await CallInAsync(alert, ct).ConfigureAwait(false))
            {
                case 1: calledIn++; break;
                case -1: skipped++; break;
            }
        }

        registry.PruneHistory(alerts.Where(a => a.Open).Select(a => a.AlertId).ToHashSet());
        if (options.SecondCallInAfterSeconds > 0)
        {
            foreach (var alert in alerts)
            {
                if (alert.Open && !registry.Has(alert.AlertId) && registry.FirstOnly(alert.AlertId) is { } first
                    && now - first.At >= TimeSpan.FromSeconds(options.SecondCallInAfterSeconds))
                {
                    switch (await SecondAsync(alert, first, ct).ConfigureAwait(false))
                    {
                        case 1: calledIn++; break;
                        case -1: skipped++; break;
                    }
                }
            }
        }

        return new CallInPassResult(calledIn, released, skipped);
    }

    /// <summary>One further call-in, to the other agent, then never again (doc 09, "Second call-in"). 1 called in, -1 nobody to call, 0 nothing to do.</summary>
    private async Task<int> SecondAsync(RedAlertFacts alert, CallInRegistry.History first, CancellationToken ct)
    {
        var primary = alert.SubjectAgentId
            ?? (alert.OwningRole is { Length: > 0 } role && role is not ("owner" or "operator") ? await world.AgentForRoleAsync(role, ct).ConfigureAwait(false) : null);
        (Guid Agent, string Reason)? target = null;
        if (primary is { } p)
        {
            if (first.Reason == "primary")
            {
                if (await world.CoverOfAsync(p, ct).ConfigureAwait(false) is { } coverId && coverId != p
                    && await world.GetAgentAsync(coverId, ct).ConfigureAwait(false) is { Retired: false, OnVacation: false })
                {
                    target = (coverId, "cover");
                }
            }
            else if (await world.GetAgentAsync(p, ct).ConfigureAwait(false) is { Retired: false, OnVacation: false })
            {
                target = (p, "primary");
            }
        }

        registry.MarkSecondDone(alert.AlertId);
        if (target is null)
        {
            await world.RecordAsync(new CallInNote("skipped", alert.AlertId, first.AgentId, "no_second_agent", 2), ct).ConfigureAwait(false);
            return -1;
        }

        var (agent, reason) = target.Value;
        if (await world.EnqueueWakeAsync(agent, alert.AlertId, ct, 2).ConfigureAwait(false))
        {
            registry.Add(alert.AlertId, agent);
            await world.ClockInAsync(agent, ct).ConfigureAwait(false);
            await world.RecordAsync(new CallInNote("called_in", alert.AlertId, agent, reason, 2), ct).ConfigureAwait(false);
            return 1;
        }

        return 0;
    }

    private bool Excluded(string kind) => options.ExcludedKindPrefixes.Any(p => kind.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>1 called in, -1 nobody could be called, 0 nothing to do.</summary>
    private async Task<int> CallInAsync(RedAlertFacts alert, CancellationToken ct)
    {
        var primary = alert.SubjectAgentId
            ?? (alert.OwningRole is { Length: > 0 } role && role is not ("owner" or "operator") ? await world.AgentForRoleAsync(role, ct).ConfigureAwait(false) : null);
        if (primary is null)
        {
            return 0; // no owning agent: this alert is for people, not for a call-in
        }

        var target = await ChooseAsync(primary.Value, ct).ConfigureAwait(false);
        if (target is null)
        {
            // Once per alert: the pass runs every 30 s and the alert may stay open for hours (doc 09).
            if (registry.FirstSkip(alert.AlertId))
            {
                await world.RecordAsync(new CallInNote("skipped", alert.AlertId, primary, "no_agent"), ct).ConfigureAwait(false);
            }

            return 0;
        }

        var (agent, reason) = target.Value;
        if (await world.EnqueueWakeAsync(agent, alert.AlertId, ct).ConfigureAwait(false))
        {
            registry.Add(alert.AlertId, agent);
            registry.NoteFirst(alert.AlertId, agent, reason, time.GetUtcNow());
            await world.ClockInAsync(agent, ct).ConfigureAwait(false);
            await world.RecordAsync(new CallInNote("called_in", alert.AlertId, agent, reason), ct).ConfigureAwait(false);
            return 1;
        }

        // The wake exists already. Still pending (restart): adopt it. Handled already: this alert had its call-in; nothing more.
        if (await world.IsWakePendingAsync(agent, alert.AlertId, ct).ConfigureAwait(false))
        {
            registry.Add(alert.AlertId, agent);
            await world.ClockInAsync(agent, ct).ConfigureAwait(false);
        }

        return 0;
    }

    private async Task<(Guid Agent, string Reason)?> ChooseAsync(Guid primary, CancellationToken ct)
    {
        var p = await world.GetAgentAsync(primary, ct).ConfigureAwait(false);
        if (p is { Retired: false, OnVacation: false })
        {
            return (primary, "primary");
        }

        if (p is null || await world.CoverOfAsync(primary, ct).ConfigureAwait(false) is not { } coverId || coverId == primary)
        {
            return null;
        }

        var c = await world.GetAgentAsync(coverId, ct).ConfigureAwait(false);
        return c is { Retired: false, OnVacation: false } ? (coverId, "cover") : null;
    }

    private async Task<int> ReleaseAsync(CancellationToken ct)
    {
        var released = 0;
        foreach (var (alertId, agent) in registry.Snapshot())
        {
            var alert = await world.GetAlertAsync(alertId, ct).ConfigureAwait(false);
            string? why = alert is not { Open: true } ? "alert_closed" : null;
            if (why is null)
            {
                var quiet = !await world.IsWakePendingAsync(agent, alertId, ct).ConfigureAwait(false)
                    && !await world.HasLiveTurnAsync(agent, ct).ConfigureAwait(false);
                if (registry.MarkQuiet(alertId, quiet))
                {
                    why = "turn_done";
                }
            }

            if (why is null || !registry.Remove(alertId))
            {
                continue;
            }

            await world.ClockOutAsync(agent, ct).ConfigureAwait(false);
            await world.RecordAsync(new CallInNote("released", alertId, agent, why), ct).ConfigureAwait(false);
            released++;
        }

        return released;
    }
}
