using Cdax.Core;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler;

/// <summary>What one poll of the pull sources did.</summary>
/// <param name="Submitted">Signals handed to the intake.</param>
/// <param name="Accepted">Signals the intake accepted.</param>
public sealed record PollReport(int Submitted, int Accepted);

/// <summary>
/// Calls every registered <see cref="IIssueSignalSource"/> and submits what it returns (doc 70 section 5). Idempotence is the intake's:
/// a signal seen before comes back as a duplicate. A source that throws is skipped for this pass and the others still run.
/// </summary>
public sealed class IssueSourcePoller(IEnumerable<IIssueSignalSource> sources, IIssueSignalIntake intake, IOptions<IssueFilerOptions> options, TimeProvider? clock = null)
{
    private static readonly Principal _self = Principal.Service("issue-filer");
    private readonly IIssueSignalSource[] _sources = [.. sources];
    private DateTimeOffset _since = (clock ?? TimeProvider.System).GetUtcNow();

    /// <summary>Runs one pass. Does nothing while the module is disabled.</summary>
    public async ValueTask<PollReport> RunOnceAsync(CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return new PollReport(0, 0);
        }

        var now = (clock ?? TimeProvider.System).GetUtcNow();
        int submitted = 0, accepted = 0;
        foreach (var source in _sources)
        {
            try
            {
                await foreach (var signal in source.PollAsync(_since, ct).ConfigureAwait(false))
                {
                    submitted++;
                    var result = await intake.SubmitAsync(signal, _self, ct).ConfigureAwait(false);
                    if (result.Outcome == IntakeOutcome.Accepted)
                    {
                        accepted++;
                    }
                }
            }
#pragma warning disable CA1031 // One failing source must not stop the others; the next pass tries it again.
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
            }
        }

        _since = now;
        return new PollReport(submitted, accepted);
    }
}
