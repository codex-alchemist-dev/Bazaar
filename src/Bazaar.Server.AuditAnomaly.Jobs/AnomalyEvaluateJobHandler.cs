using Cdax.Jobs;

namespace Bazaar.Server.AuditAnomaly.Jobs;

/// <summary>The <c>audit-anomaly.evaluate</c> job (doc 48 section 5.6, PROPOSED): one evaluation pass per run.</summary>
public sealed class AnomalyEvaluateJobHandler(AnomalyEvaluator evaluator) : IJobHandler
{
    public const string JobKind = "audit-anomaly.evaluate";

    public string Kind => JobKind;

    public async Task HandleAsync(JobRecord job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        await evaluator.EvaluateAsync(ct).ConfigureAwait(false);
    }
}
