using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Cdax.Kodo.Contracts;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler.Sources.Kodo;

/// <summary>
/// Maps Kodo's health snapshot (doc 46 section 15, the documented read contract) to signals (doc 70 sections 10.2 and 10.3). Only a
/// <c>red</c> component that has stayed red for the minimum open time files, so a flap files nothing, and amber never does. A component
/// whose id starts with <c>module.</c> is a silent module (PROPOSED id convention, doc 70 section 10.3); every other id is an incident.
/// The observation time is when the component turned red, so a restart cannot count the same episode twice.
/// </summary>
public static class KodoIssues
{
    /// <summary>The incident signal kind.</summary>
    public const string IncidentKind = "kodo.incident";

    /// <summary>The silent-module signal kind.</summary>
    public const string SilentKind = "module.silent";

    /// <summary>The source id.</summary>
    public const string SourceId = "issue-filer-source-kodo";

    /// <summary>The prefix that marks a module's component id (PROPOSED).</summary>
    public const string ModulePrefix = "module.";

    /// <summary>The red components of <paramref name="snapshot"/> that are old enough, as signals of <paramref name="kind"/>.</summary>
    public static IEnumerable<IssueSignal> Signals(KodoStatusSnapshotDto snapshot, string kind, TimeSpan minOpen, DateTimeOffset now, SignalScope scope)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        foreach (var component in snapshot.Components)
        {
            if (!string.Equals(component.State, "red", StringComparison.Ordinal) || now - component.Since < minOpen)
            {
                continue;
            }

            var isModule = component.Id.StartsWith(ModulePrefix, StringComparison.Ordinal);
            if (isModule != string.Equals(kind, SilentKind, StringComparison.Ordinal))
            {
                continue;
            }

            if (isModule)
            {
                var rest = component.Id[ModulePrefix.Length..];
                var dot = rest.LastIndexOf('.');
                var moduleId = dot > 0 ? rest[..dot] : rest;
                var check = dot > 0 ? rest[(dot + 1)..] : "readiness";
                yield return new IssueSignal(
                    SilentKind, SourceId, $"module.silent:{moduleId}", scope, Severity.Error, $"Module not responding: {moduleId}",
                    new Dictionary<string, string>
                    {
                        ["module_id"] = moduleId,
                        ["check"] = check,
                        ["since"] = component.Since.ToString("O", CultureInfo.InvariantCulture),
                        ["cause"] = component.Cause ?? "unknown",
                    },
                    null,
                    component.Since);
            }
            else
            {
                yield return new IssueSignal(
                    IncidentKind, SourceId, $"kodo:{component.Id}:{scope.Id}", scope, Severity.Error, $"Incident: {component.Id} red",
                    new Dictionary<string, string>
                    {
                        ["probe"] = component.Id,
                        ["state"] = component.State,
                        ["since"] = component.Since.ToString("O", CultureInfo.InvariantCulture),
                        ["cause"] = component.Cause ?? "unknown",
                        ["kodo_state"] = snapshot.Status.State,
                    },
                    null,
                    component.Since);
            }
        }
    }
}

/// <summary>Pull source over <see cref="Bazaar.Server.Kodo.IKodoStatusSource"/>. Remembers each (component, since) it has handed out; the intake's duplicate check covers a restart.</summary>
public sealed class KodoIssueSource(string signalKind, Bazaar.Server.Kodo.IKodoStatusSource status, IOptions<IssueFilerOptions> options, TimeProvider? clock = null) : IIssueSignalSource
{
    private readonly HashSet<string> _sent = [];

    /// <inheritdoc />
    public string SourceId => KodoIssues.SourceId;

    /// <inheritdoc />
    public string SignalKind => signalKind;

    /// <inheritdoc />
    public async IAsyncEnumerable<IssueSignal> PollAsync(DateTimeOffset since, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        var o = options.Value;
        if (!o.KodoSourceEnabled || !status.Enabled || status.Latest is not { } snapshot)
        {
            yield break;
        }

        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var scope = new SignalScope("install", o.InstallScopeId);
        foreach (var signal in KodoIssues.Signals(snapshot, signalKind, TimeSpan.FromMinutes(o.KodoMinOpenMinutes), now, scope))
        {
            ct.ThrowIfCancellationRequested();
            if (_sent.Add(signal.Fingerprint + "|" + signal.ObservedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)))
            {
                yield return signal;
            }
        }
    }
}

/// <summary>Template for <c>kodo.incident</c>.</summary>
public sealed class KodoIncidentTemplate : IIssueTemplate
{
    /// <inheritdoc />
    public string SignalKind => KodoIssues.IncidentKind;

    /// <inheritdoc />
    public string TemplateVersion => "kodo-incident-1";

    /// <inheritdoc />
    public IReadOnlySet<string> DeclaredFactKeys { get; } = new HashSet<string>(StringComparer.Ordinal) { "probe", "state", "since", "cause", "kodo_state" };

    /// <inheritdoc />
    public RenderedIssue Render(IssueSignal signal, GroupSummary group, string filedBy)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(group);
        var probe = signal.Facts.GetValueOrDefault("probe", "unknown");
        var marker = IssueTemplateText.Marker(signal.Fingerprint);
        var body = new StringBuilder();
        body.Append(marker).Append("\n\n").Append(IssueTemplateText.FiledLine(filedBy)).Append("\n\n");
        body.Append("- Probe: ").Append(IssueTemplateText.Inline(probe)).Append('\n');
        body.Append("- State: ").Append(IssueTemplateText.Inline(signal.Facts.GetValueOrDefault("state", "red"))).Append('\n');
        body.Append("- Cause code: ").Append(IssueTemplateText.Inline(signal.Facts.GetValueOrDefault("cause", "unknown"))).Append('\n');
        body.Append("- Overall Kodo state: ").Append(IssueTemplateText.Inline(signal.Facts.GetValueOrDefault("kodo_state", "unknown"))).Append('\n');
        body.Append("- Red since: ").Append(IssueTemplateText.Inline(signal.Facts.GetValueOrDefault("since", "unknown"))).Append('\n');
        body.Append("- First seen: ").Append(IssueTemplateText.Inline(group.FirstSeenAt.ToString("O", CultureInfo.InvariantCulture))).Append('\n');
        body.Append("- Last seen: ").Append(IssueTemplateText.Inline(group.LastSeenAt.ToString("O", CultureInfo.InvariantCulture))).Append('\n');
        body.Append("- Times seen: ").Append(group.OccurrenceCount.ToString(CultureInfo.InvariantCulture)).Append('\n');
        body.Append("\nSee the incident in the Monitor pane by the probe id. No host names, paths or log lines are included.\n");
        return new RenderedIssue(IssueTemplateText.Title($"Incident: {probe} red"), body.ToString(), marker, ["bazaar-auto"]);
    }
}

/// <summary>Template for <c>module.silent</c>.</summary>
public sealed class ModuleSilentTemplate : IIssueTemplate
{
    /// <inheritdoc />
    public string SignalKind => KodoIssues.SilentKind;

    /// <inheritdoc />
    public string TemplateVersion => "module-silent-1";

    /// <inheritdoc />
    public IReadOnlySet<string> DeclaredFactKeys { get; } = new HashSet<string>(StringComparer.Ordinal) { "module_id", "check", "since", "cause" };

    /// <inheritdoc />
    public RenderedIssue Render(IssueSignal signal, GroupSummary group, string filedBy)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(group);
        var module = signal.Facts.GetValueOrDefault("module_id", "unknown");
        var marker = IssueTemplateText.Marker(signal.Fingerprint);
        var body = new StringBuilder();
        body.Append(marker).Append("\n\n").Append(IssueTemplateText.FiledLine(filedBy)).Append("\n\n");
        body.Append("- Module: ").Append(IssueTemplateText.Inline(module)).Append('\n');
        body.Append("- Failed check: ").Append(IssueTemplateText.Inline(signal.Facts.GetValueOrDefault("check", "readiness"))).Append('\n');
        body.Append("- Cause code: ").Append(IssueTemplateText.Inline(signal.Facts.GetValueOrDefault("cause", "unknown"))).Append('\n');
        body.Append("- Not responding since: ").Append(IssueTemplateText.Inline(signal.Facts.GetValueOrDefault("since", "unknown"))).Append('\n');
        body.Append("- Times seen: ").Append(group.OccurrenceCount.ToString(CultureInfo.InvariantCulture)).Append('\n');
        body.Append("\nNo stack traces or configuration values are included.\n");
        return new RenderedIssue(IssueTemplateText.Title($"Module not responding: {module}"), body.ToString(), marker, ["bazaar-auto"]);
    }
}
