using System.Globalization;
using System.Text;
using Bazaar.Server.Agents.LoopGuard;
using Cdax.Core;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler.Sources.LoopGuard;

/// <summary>
/// The loop-guard signal and template (doc 70 sections 6.8 and 10.5). Aggregated only: the guard kind, how many agents were involved and the
/// agent-runtime and prompt-pack versions. No agent id or name, GC, message text, tool argument or the verdict's free-text reason ever
/// enters a signal, because those are an agent's private working memory and may carry untrusted input.
/// </summary>
public static class LoopGuardIssue
{
    /// <summary>The signal kind.</summary>
    public const string SignalKind = "agent.loop_guard";

    /// <summary>The source id.</summary>
    public const string SourceId = "issue-filer-source-loop-guard";

    /// <summary>Builds the signal for a tripped verdict, or null when the verdict is not a trip.</summary>
    public static IssueSignal? ToSignal(GuardVerdict verdict, string runtimeVersion, string promptPackVersion, SignalScope scope, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        if (verdict.Kind is not { } kind)
        {
            return null;
        }

        return ToSignal(KindName(kind), verdict.AgentIds.Length, runtimeVersion, promptPackVersion, scope, at);
    }

    /// <summary>Builds the signal from the wire kind name and the number of agents involved. Nothing else about the trip is accepted.</summary>
    public static IssueSignal ToSignal(string name, int agentsInvolved, string runtimeVersion, string promptPackVersion, SignalScope scope, DateTimeOffset at)
    {
        return new IssueSignal(
            SignalKind,
            SourceId,
            $"loop_guard:{name}:{runtimeVersion}",
            scope,
            Severity.Warning,
            $"Loop guard {name} tripped",
            new Dictionary<string, string>
            {
                ["guard_kind"] = name,
                ["agents_involved"] = agentsInvolved.ToString(CultureInfo.InvariantCulture),
                ["runtime_version"] = runtimeVersion,
                ["prompt_pack_version"] = promptPackVersion,
            },
            runtimeVersion,
            at);
    }

    /// <summary>The stable wire name of a guard kind.</summary>
    public static string KindName(GuardKind kind) => kind switch
    {
        GuardKind.PingPong => "ping_pong",
        GuardKind.MentionDepth => "mention_depth",
        GuardKind.WakesPerHour => "wakes_per_hour",
        GuardKind.ThreadAgentMessages => "thread_agent_messages",
        GuardKind.RepeatToolCall => "repeat_tool_call",
        _ => "unknown",
    };
}

/// <summary>The template for <c>agent.loop_guard</c>.</summary>
public sealed class LoopGuardIssueTemplate : IIssueTemplate
{
    /// <inheritdoc />
    public string SignalKind => LoopGuardIssue.SignalKind;

    /// <inheritdoc />
    public string TemplateVersion => "loop-guard-1";

    /// <inheritdoc />
    public IReadOnlySet<string> DeclaredFactKeys { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "guard_kind", "agents_involved", "runtime_version", "prompt_pack_version",
    };

    /// <inheritdoc />
    public RenderedIssue Render(IssueSignal signal, GroupSummary group, string filedBy)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(group);
        var kind = signal.Facts.GetValueOrDefault("guard_kind", "unknown");
        var marker = IssueTemplateText.Marker(signal.Fingerprint);
        var body = new StringBuilder();
        body.Append(marker).Append("\n\n").Append(IssueTemplateText.FiledLine(filedBy)).Append("\n\n");
        body.Append("- Guard kind: ").Append(IssueTemplateText.Inline(kind)).Append('\n');
        body.Append("- Trips seen: ").Append(group.OccurrenceCount.ToString(CultureInfo.InvariantCulture)).Append('\n');
        body.Append("- First seen: ").Append(IssueTemplateText.Inline(group.FirstSeenAt.ToString("O", CultureInfo.InvariantCulture))).Append('\n');
        body.Append("- Last seen: ").Append(IssueTemplateText.Inline(group.LastSeenAt.ToString("O", CultureInfo.InvariantCulture))).Append('\n');
        body.Append("- Agents involved in the latest trip: ").Append(IssueTemplateText.Inline(signal.Facts.GetValueOrDefault("agents_involved", "0"))).Append('\n');
        body.Append("- Agent runtime version: ").Append(IssueTemplateText.Inline(signal.Facts.GetValueOrDefault("runtime_version", "unknown"))).Append('\n');
        body.Append("- Prompt pack version: ").Append(IssueTemplateText.Inline(signal.Facts.GetValueOrDefault("prompt_pack_version", "unknown"))).Append('\n');
        body.Append("\nThis is an aggregated report that a guard may be mis-tuned or a prompt pack may loop. It names no agent, chat or message.\n");
        return new RenderedIssue(IssueTemplateText.Title($"Loop guard tripped: {kind}"), body.ToString(), marker, ["bazaar-auto"]);
    }
}

/// <summary>Reports tripped verdicts to the Issue Filer. Off unless <c>issuefiler.source.agent.loop_guard.enabled</c> is on.</summary>
public sealed class LoopGuardIssueReporter(IIssueSignalIntake intake, IOptions<IssueFilerOptions> options, TimeProvider? clock = null)
{
    private static readonly Principal _self = Principal.Service("issue-filer-source-loop-guard");

    /// <summary>Submits a trip described by its kind name and agent count. Returns null when the source is off.</summary>
    public async ValueTask<IntakeResult?> ReportAsync(string kindName, int agentsInvolved, string runtimeVersion, string promptPackVersion, CancellationToken ct)
    {
        if (!options.Value.LoopGuardSourceEnabled)
        {
            return null;
        }

        var signal = LoopGuardIssue.ToSignal(kindName, agentsInvolved, runtimeVersion, promptPackVersion, new SignalScope("install", options.Value.InstallScopeId), (clock ?? TimeProvider.System).GetUtcNow());
        return await intake.SubmitAsync(signal, _self, ct).ConfigureAwait(false);
    }

    /// <summary>Submits the verdict when it is a trip and the source is on. Returns null when nothing was submitted.</summary>
    public async ValueTask<IntakeResult?> ReportAsync(GuardVerdict verdict, string runtimeVersion, string promptPackVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        if (!options.Value.LoopGuardSourceEnabled)
        {
            return null;
        }

        var signal = LoopGuardIssue.ToSignal(verdict, runtimeVersion, promptPackVersion, new SignalScope("install", options.Value.InstallScopeId), (clock ?? TimeProvider.System).GetUtcNow());
        return signal is null ? null : await intake.SubmitAsync(signal, _self, ct).ConfigureAwait(false);
    }
}

/// <summary>The versions a loop-guard issue names. The default reads the agent runtime assembly's version and has no prompt-pack version.</summary>
public interface ILoopGuardVersions
{
    /// <summary>The agent runtime version.</summary>
    string RuntimeVersion { get; }

    /// <summary>The prompt-pack version.</summary>
    string PromptPackVersion { get; }
}

/// <summary>Reports each handled loop trip to the Issue Filer (doc 06 observer, doc 70 section 10.5). Only the kind and the agent count are used.</summary>
public sealed class LoopGuardTripObserver(LoopGuardIssueReporter reporter, ILoopGuardVersions versions) : Bazaar.LoopGuard.Abstractions.ILoopTripObserver
{
    /// <inheritdoc />
    public async Task ObserveAsync(Bazaar.LoopGuard.Abstractions.LoopTrip trip, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(trip);
        await reporter.ReportAsync(trip.Kind, trip.AgentIds.Count, versions.RuntimeVersion, versions.PromptPackVersion, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class DefaultLoopGuardVersions : ILoopGuardVersions
{
    public string RuntimeVersion { get; } = typeof(Bazaar.Server.Agents.LoopGuard.ILoopGuard).Assembly.GetName().Version?.ToString(3) ?? "unknown";

    public string PromptPackVersion => "unversioned";
}
