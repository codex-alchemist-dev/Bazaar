using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler.Sources.Chaos;

/// <summary>One finding of a chaos run (doc 46 section 17.3, doc 70 section 10.6). Chaos runs in a sandbox, so a finding says nothing about production data.</summary>
/// <param name="FindingKind"><see cref="ChaosIssues.DataLoss"/> or <see cref="ChaosIssues.AbortTimeout"/>.</param>
/// <param name="ExperimentKind">The experiment kind from the signed catalogue, such as <c>kill_module</c>.</param>
/// <param name="Score">The run's resilience score, 0 to 100, when known.</param>
/// <param name="Capped">True when the data-loss cap applied to the score.</param>
/// <param name="At">When the run finished.</param>
public sealed record ChaosFinding(string FindingKind, string ExperimentKind, int? Score, bool Capped, DateTimeOffset At);

/// <summary>
/// The narrow port this source reads (PROPOSED, doc 70 section 10.6): findings of finished chaos runs, newest last. Kodo's chaos report
/// is mapped to it by a host adapter; this module never reads Kodo's chaos internals.
/// </summary>
public interface IChaosFindingFeed
{
    /// <summary>The findings of runs that finished after <paramref name="since"/>.</summary>
    /// <param name="since">The lower bound, exclusive.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The findings, oldest first.</returns>
    ValueTask<IReadOnlyList<ChaosFinding>> FindingsSinceAsync(DateTimeOffset since, CancellationToken ct);
}

/// <summary>Constants and the mapping from a chaos finding to a signal.</summary>
public static class ChaosIssues
{
    /// <summary>The signal kind.</summary>
    public const string Kind = "chaos.finding";

    /// <summary>The source id.</summary>
    public const string SourceId = "issue-filer-source-chaos";

    /// <summary>A data-loss invariant failed in the sandbox.</summary>
    public const string DataLoss = "data_loss";

    /// <summary>An experiment did not stop within the abort deadline.</summary>
    public const string AbortTimeout = "abort_timeout";

    /// <summary>Maps a finding to a signal. Fingerprint <c>chaos:&lt;finding kind&gt;:&lt;experiment kind&gt;</c>, so repeats dedupe. Unknown finding kinds map to nothing.</summary>
    public static IssueSignal? ToSignal(ChaosFinding finding, SignalScope scope)
    {
        ArgumentNullException.ThrowIfNull(finding);
        if (finding.FindingKind is not (DataLoss or AbortTimeout) || string.IsNullOrWhiteSpace(finding.ExperimentKind))
        {
            return null;
        }

        var facts = new Dictionary<string, string>
        {
            ["finding_kind"] = finding.FindingKind,
            ["experiment_kind"] = finding.ExperimentKind,
            ["capped"] = finding.Capped ? "true" : "false",
            ["observed"] = finding.At.ToString("O", CultureInfo.InvariantCulture),
        };
        if (finding.Score is { } score)
        {
            facts["score"] = score.ToString(CultureInfo.InvariantCulture);
        }

        return new IssueSignal(
            Kind, SourceId, $"chaos:{finding.FindingKind}:{finding.ExperimentKind}", scope, Severity.Error,
            $"Chaos finding: {finding.FindingKind} in {finding.ExperimentKind}", facts, null, finding.At);
    }
}

/// <summary>Pull source over <see cref="IChaosFindingFeed"/>. Off until <c>issuefiler.source.chaos.enabled</c> is on.</summary>
public sealed class ChaosIssueSource(IChaosFindingFeed feed, IOptions<IssueFilerOptions> options) : IIssueSignalSource
{
    /// <inheritdoc />
    public string SourceId => ChaosIssues.SourceId;

    /// <inheritdoc />
    public string SignalKind => ChaosIssues.Kind;

    /// <inheritdoc />
    public async IAsyncEnumerable<IssueSignal> PollAsync(DateTimeOffset since, [EnumeratorCancellation] CancellationToken ct)
    {
        var o = options.Value;
        if (!o.ChaosSourceEnabled)
        {
            yield break;
        }

        var scope = new SignalScope("install", o.InstallScopeId);
        foreach (var finding in await feed.FindingsSinceAsync(since, ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (ChaosIssues.ToSignal(finding, scope) is { } signal)
            {
                yield return signal;
            }
        }
    }
}

/// <summary>Template for <c>chaos.finding</c>. The body says plainly that the finding is about the sandbox.</summary>
public sealed class ChaosFindingTemplate : IIssueTemplate
{
    /// <inheritdoc />
    public string SignalKind => ChaosIssues.Kind;

    /// <inheritdoc />
    public string TemplateVersion => "chaos-finding-1";

    /// <inheritdoc />
    public IReadOnlySet<string> DeclaredFactKeys { get; } = new HashSet<string>(StringComparer.Ordinal) { "finding_kind", "experiment_kind", "capped", "observed", "score" };

    /// <inheritdoc />
    public RenderedIssue Render(IssueSignal signal, GroupSummary group, string filedBy)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(group);
        var kind = signal.Facts.GetValueOrDefault("finding_kind", "unknown");
        var experiment = signal.Facts.GetValueOrDefault("experiment_kind", "unknown");
        var marker = IssueTemplateText.Marker(signal.Fingerprint);
        var body = new StringBuilder();
        body.Append(marker).Append("\n\n").Append(IssueTemplateText.FiledLine(filedBy)).Append("\n\n");
        body.Append("- Finding: ").Append(IssueTemplateText.Inline(kind)).Append('\n');
        body.Append("- Experiment: ").Append(IssueTemplateText.Inline(experiment)).Append('\n');
        if (signal.Facts.TryGetValue("score", out var score))
        {
            body.Append("- Resilience score: ").Append(IssueTemplateText.Inline(score)).Append(" (capped: ").Append(IssueTemplateText.Inline(signal.Facts.GetValueOrDefault("capped", "false"))).Append(")\n");
        }

        body.Append("- Observed: ").Append(IssueTemplateText.Inline(signal.Facts.GetValueOrDefault("observed", "unknown"))).Append('\n');
        body.Append("- Times seen: ").Append(group.OccurrenceCount.ToString(CultureInfo.InvariantCulture)).Append('\n');
        body.Append("\nThis came from a chaos run in the sandbox copy with fake data. It is a report about the sandbox, not a claim about production, and no company data is included.\n");
        return new RenderedIssue(IssueTemplateText.Title($"Chaos finding: {kind} in {experiment}"), body.ToString(), marker, ["bazaar-auto"]);
    }
}
