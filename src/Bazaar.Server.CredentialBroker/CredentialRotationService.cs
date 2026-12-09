using System.Collections.Concurrent;
using Bazaar.Degradation;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.CredentialBroker;

/// <summary>
/// Rotates secret classes (doc 48 section 10). The steps are: audit the start, re-wrap under a new key (the old key stays active), test call
/// with the new key, and only then retire the old key. If the test call fails (or throws), the candidate is discarded, the old key stays
/// active and the failure is audited. Every step writes an audit entry. A rotation never touches a secret value here: the class does the work
/// and reports a pass or a failure.
/// </summary>
internal sealed class CredentialRotationService(
    IEnumerable<IRotatableSecretClass> classes,
    IRotationStateStore state,
    CredentialBrokerOptions options,
    BrokerAuditor audit,
    TimeProvider time) : ICredentialRotationService
{
    private readonly Dictionary<string, IRotatableSecretClass> _classes = classes.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public async Task<RotationResult> RotateAsync(string secretClass, RotationTrigger trigger, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secretClass);
        if (!_classes.TryGetValue(secretClass, out var cls))
        {
            return new RotationResult(secretClass, RotationOutcome.UnknownClass, "no such secret class");
        }

        var gate = _gates.GetOrAdd(cls.Name, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await RotateCoreAsync(cls, trigger, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RotationResult>> RunDueAsync(CancellationToken ct = default)
    {
        var results = new List<RotationResult>();
        foreach (var cls in _classes.Values)
        {
            DateTimeOffset? last;
            try
            {
                last = await state.GetLastRotatedAsync(cls.Name, ct).ConfigureAwait(false);
            }
            catch (PartUnavailableException e)
            {
                results.Add(new RotationResult(cls.Name, RotationOutcome.Unavailable, e.Message));
                continue;
            }

            if (last is { } at && time.GetUtcNow() - at < options.IntervalFor(cls.Name))
            {
                continue;
            }

            results.Add(await RotateAsync(cls.Name, RotationTrigger.Scheduled, ct).ConfigureAwait(false));
        }

        return results;
    }

    private async Task<RotationResult> RotateCoreAsync(IRotatableSecretClass cls, RotationTrigger trigger, CancellationToken ct)
    {
        try
        {
            await audit.WriteAsync(BrokerAuditor.RotationStarted, w =>
            {
                w.WriteString("class", cls.Name);
                w.WriteString("trigger", trigger.ToString());
            }, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new RotationResult(cls.Name, RotationOutcome.Failed, "the audit entry could not be written; nothing was rotated");
        }

        string candidate;
        try
        {
            candidate = await cls.RewrapAsync(ct).ConfigureAwait(false);
        }
        catch (RotationWaitingForUploadException e)
        {
            // Not a failure of the old key: it stays active and the owner is asked for a new one. No last-rotated time is recorded.
            return await FailAsync(cls.Name, RotationOutcome.WaitingForUpload, "rewrap", "waiting for upload: " + e.Message + "; the old key stays active", ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return await FailAsync(cls.Name, e is PartUnavailableException ? RotationOutcome.Unavailable : RotationOutcome.Failed, "rewrap", e.GetType().Name, ct).ConfigureAwait(false);
        }

        bool passed;
        string testDetail = "the test call did not pass";
        try
        {
            passed = await cls.TestCallAsync(candidate, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            passed = false;
            testDetail = "the test call threw " + e.GetType().Name;
        }

        if (!passed)
        {
            await DiscardQuietlyAsync(cls, candidate, ct).ConfigureAwait(false);
            return await FailAsync(cls.Name, RotationOutcome.TestCallFailed, "test_call", testDetail + "; the old key stays active", ct).ConfigureAwait(false);
        }

        try
        {
            await cls.RetireOldAsync(candidate, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await DiscardQuietlyAsync(cls, candidate, ct).ConfigureAwait(false);
            return await FailAsync(cls.Name, RotationOutcome.Failed, "retire", e.GetType().Name + "; the old key stays active", ct).ConfigureAwait(false);
        }

        await audit.TryWriteAsync(BrokerAuditor.RotationRetired, w =>
        {
            w.WriteString("class", cls.Name);
            w.WriteString("trigger", trigger.ToString());
            w.WriteString("candidate", candidate);
        }, ct).ConfigureAwait(false);

        var detail = "the new key passed its test call and the old key was retired";
        try
        {
            await state.SetLastRotatedAsync(cls.Name, time.GetUtcNow(), ct).ConfigureAwait(false);
        }
        catch (PartUnavailableException)
        {
            detail += "; the rotation time could not be recorded";
        }

        return new RotationResult(cls.Name, RotationOutcome.Rotated, detail);
    }

    private static async Task DiscardQuietlyAsync(IRotatableSecretClass cls, string candidate, CancellationToken ct)
    {
        try
        {
            await cls.DiscardAsync(candidate, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The old key is untouched either way.
        }
    }

    private async Task<RotationResult> FailAsync(string name, RotationOutcome outcome, string step, string detail, CancellationToken ct)
    {
        await audit.TryWriteAsync(BrokerAuditor.RotationFailed, w =>
        {
            w.WriteString("class", name);
            w.WriteString("step", step);
            w.WriteString("outcome", outcome.ToString());
            w.WriteString("detail", detail);
        }, ct).ConfigureAwait(false);
        return new RotationResult(name, outcome, detail);
    }
}

/// <summary>Runs <see cref="ICredentialRotationService.RunDueAsync"/> on a fixed check interval. A failed pass is skipped and tried again at the next tick.</summary>
internal sealed class RotationScheduler(ICredentialRotationService rotation, TimeProvider time, TimeSpan checkInterval) : BackgroundService
{
    /// <summary>The shipped check interval. The per-class intervals decide what is due; this only decides how often the schedule is read.</summary>
    internal static readonly TimeSpan DefaultCheckInterval = TimeSpan.FromMinutes(15);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(checkInterval, time);
        try
        {
            do
            {
                try
                {
                    await rotation.RunDueAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // Next tick tries again; the failure was audited by the service where a step failed.
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }
}
