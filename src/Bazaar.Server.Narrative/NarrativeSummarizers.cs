using System.Text;
using System.Text.RegularExpressions;

namespace Bazaar.Server.Narrative;

/// <summary>
/// A summarizer that fills a template from the facts (doc 76 section 8.4: deterministic summarizers, templates over structured facts;
/// no model writes text, which is OPEN in section 16 question 6). <c>{name}</c> is replaced by the fact of that name, or by
/// <c>unknown</c> when the fact is absent. Control characters are dropped and a value is cut at 120 characters, so one fact cannot flood
/// or forge a line. The full facts stay in <see cref="NarrativeEvent.Detail"/>.
/// </summary>
public sealed partial class TemplateNarrativeSummarizer(string stage, string template) : INarrativeSummarizer
{
    private const int _maxValue = 120;

    /// <inheritdoc />
    public string Stage { get; } = !string.IsNullOrWhiteSpace(stage) ? stage : throw new ArgumentException("A stage is required.", nameof(stage));

    /// <inheritdoc />
    public NarrativeEvent Summarize(NarrativeContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var summary = Placeholder().Replace(template, match =>
            ctx.Facts.TryGetValue(match.Groups[1].Value, out var value) ? Clean(value) : "unknown");
        return new NarrativeEvent(
            Guid.NewGuid(), ctx.SubjectKind, ctx.SubjectId, Stage, summary, ctx.Facts, ctx.TriggeredBy, ctx.OccurredAt, ctx.Links);
    }

    private static string Clean(string value)
    {
        var text = new StringBuilder(Math.Min(value.Length, _maxValue));
        foreach (var c in value)
        {
            if (!char.IsControl(c))
            {
                text.Append(c);
            }

            if (text.Length == _maxValue)
            {
                break;
            }
        }

        return text.ToString();
    }

    [GeneratedRegex(@"\{([a-z_]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();
}

/// <summary>
/// The stages the first emitters use (doc 76 section 8.4 names the reimport ones; the Kanban and setting stages are from work package 16).
/// The wording is a first draft of the templates; the facts they read are the contract. A setting's value is never a fact here: it may be
/// a secret, so only the key is named.
/// </summary>
public static class NarrativeStages
{
    /// <summary>A re-import was compared with the current state.</summary>
    public const string ReimportDiffed = "reimport.diffed";

    /// <summary>A person decided one re-import conflict.</summary>
    public const string ReimportConflictDecided = "reimport.conflict.decided";

    /// <summary>A re-import was committed.</summary>
    public const string ReimportCommit = "reimport.commit";

    /// <summary>A Kanban task moved between columns.</summary>
    public const string KanbanTransitioned = "kanban.transitioned";

    /// <summary>A setting changed.</summary>
    public const string SettingChanged = "setting.changed";

    /// <summary>The template summarizers for the stages above.</summary>
    public static IReadOnlyList<INarrativeSummarizer> DefaultSummarizers { get; } =
    [
        new TemplateNarrativeSummarizer(ReimportDiffed, "Re-import compared with the current state: {fields_applied} fields applied, {conflicts} conflicts to review."),
        new TemplateNarrativeSummarizer(ReimportConflictDecided, "Conflict on {field} resolved by {decided_by} ({choice})."),
        new TemplateNarrativeSummarizer(ReimportCommit, "Re-import committed: {fields_applied} fields applied."),
        new TemplateNarrativeSummarizer(KanbanTransitioned, "Moved from {from} to {to}."),
        new TemplateNarrativeSummarizer(SettingChanged, "Setting {key} was changed."),
    ];
}

/// <summary>
/// The one chokepoint emitters call (doc 76 section 8.1: one summarizer per stage, no caller knows the track exists). A stage with no
/// summarizer, or a summarizer that throws, emits nothing: narrative never fails the caller.
/// </summary>
public sealed class NarrativeEmitter(INarrativeSink sink, IEnumerable<INarrativeSummarizer> summarizers)
{
    private readonly Dictionary<string, INarrativeSummarizer> _byStage = summarizers
        .GroupBy(s => s.Stage, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);

    /// <summary>Summarizes and emits one stage. Returns false when nothing was emitted.</summary>
    public bool Emit(NarrativeContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (!_byStage.TryGetValue(ctx.Stage, out var summarizer))
        {
            return false;
        }

        NarrativeEvent evt;
        try
        {
            evt = summarizer.Summarize(ctx);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }

        sink.Emit(evt);
        return true;
    }
}
