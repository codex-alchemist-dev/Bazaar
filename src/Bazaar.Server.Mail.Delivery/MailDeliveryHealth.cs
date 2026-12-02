using System.Globalization;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Kodo.Modules;

namespace Bazaar.Server.Mail.Delivery;

/// <summary>
/// The delivery module's health (doc 46 section 10): the probe rollup of the module, plus the held-mail sweeper. Held mail that has used up
/// its retries turns readiness to warn and is counted in the facts, so the operator sees it; nothing here releases or drops mail.
/// </summary>
public sealed class MailDeliveryHealth(IModuleHealth probes, HeldMailSweepState state, TimeProvider clock) : IModuleHealth
{
    /// <summary>A pass older than this when held mail exists is reported as stalled.</summary>
    private static readonly TimeSpan _stallAfter = TimeSpan.FromHours(1);

    /// <inheritdoc />
    public string ModuleId => probes.ModuleId;

    /// <inheritdoc />
    public IReadOnlyList<DependencyDeclaration> Dependencies => probes.Dependencies;

    /// <inheritdoc />
    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) => probes.LivenessAsync(ct);

    /// <inheritdoc />
    public async ValueTask<HealthResult> ReadinessAsync(CancellationToken ct)
    {
        var inner = await probes.ReadinessAsync(ct).ConfigureAwait(false);
        var (stats, lastPassAt, failed) = state.Snapshot;
        var facts = new Dictionary<string, string>(inner.Facts ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        var problems = new List<string>();
        if (stats is not null)
        {
            facts["held_total"] = stats.Total.ToString(CultureInfo.InvariantCulture);
            facts["held_exhausted"] = stats.Exhausted.ToString(CultureInfo.InvariantCulture);
            if (stats.OldestReceivedAt is { } oldest)
            {
                facts["held_oldest"] = oldest.ToString("O", CultureInfo.InvariantCulture);
            }

            if (stats.Exhausted > 0)
            {
                problems.Add($"{stats.Exhausted} held mail message(s) used all their retries and need the operator");
            }
        }

        if (lastPassAt is { } at)
        {
            facts["sweeper_last_pass"] = at.ToString("O", CultureInfo.InvariantCulture);
            if (failed)
            {
                problems.Add("the held-mail sweeper could not read the held mail");
            }
            else if (stats is { Total: > 0 } && clock.GetUtcNow() - at > _stallAfter)
            {
                problems.Add("the held-mail sweeper has not run for over an hour");
            }
        }

        if (problems.Count == 0)
        {
            return new HealthResult(inner.Status, inner.Reason, facts);
        }

        var reason = string.Join("; ", problems);
        if (inner.Status == HealthStatus.Fail)
        {
            return new HealthResult(HealthStatus.Fail, inner.Reason + "; " + reason, facts);
        }

        return new HealthResult(HealthStatus.Warn, inner.Reason is { } r ? r + "; " + reason : reason, facts);
    }

    /// <inheritdoc />
    public ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct) => probes.SelfTestAsync(scope, ct);
}
