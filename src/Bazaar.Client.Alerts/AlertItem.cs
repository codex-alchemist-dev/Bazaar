using System.Globalization;
using System.Text;
using Bazaar.Contracts.Alerts;

namespace Bazaar.Client.Alerts;

/// <summary>Life-cycle state of a live alert as the pane shows it.</summary>
public enum AlertItemState
{
    Open,
    Acknowledged,
    Snoozed,
}

/// <summary>
/// One alert as a row: the tier, the state in words, and the display line built from the kind and the ids (docs/design/96 section 5).
/// The server sends no text, so there is none to trust: ids are cleaned and shortened here, and shown as references.
/// </summary>
public sealed record AlertItem(
    Guid Id,
    string TierKey,
    string TierName,
    int TierRank,
    string ThemeToken,
    AlertItemState State,
    string Kind,
    string Line,
    string SubjectRef,
    DateTimeOffset OpenedAt,
    DateTimeOffset? SnoozedUntil,
    bool CanAct)
{
    /// <summary>The state in words, so colour is never the only carrier (the tier word and this word both show).</summary>
    public string StateWord => State switch
    {
        AlertItemState.Acknowledged => "Acknowledged",
        AlertItemState.Snoozed => "Snoozed",
        _ => "Open",
    };

    /// <summary>Acknowledge applies to an Open alert the caller may act on.</summary>
    public bool CanAcknowledge => CanAct && State == AlertItemState.Open;

    /// <summary>Snooze applies to a live alert that is not already snoozed. The server refuses a top-tier alert that is not yet acknowledged.</summary>
    public bool CanSnooze => CanAct && State != AlertItemState.Snoozed;

    /// <summary>Resolve applies to any live alert the caller may act on.</summary>
    public bool CanResolve => CanAct;

    /// <summary>One line for the list and for screen readers.</summary>
    public string Summary => $"{TierName}: {Line}, {StateWord}";

    /// <summary>Builds the row from the wire alert. An unknown state word reads as Open, the safe, most visible reading.</summary>
    public static AlertItem From(AlertDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        return new AlertItem(
            dto.Id,
            dto.TierKey,
            string.IsNullOrWhiteSpace(dto.TierName) ? dto.TierKey : dto.TierName,
            dto.TierRank,
            dto.ThemeToken,
            dto.State switch
            {
                "acknowledged" => AlertItemState.Acknowledged,
                "snoozed" => AlertItemState.Snoozed,
                _ => AlertItemState.Open,
            },
            dto.Kind,
            AlertDisplayLine.Build(dto.Kind, dto.PayloadIds),
            dto.SubjectRef,
            dto.OpenedAt,
            dto.SnoozedUntil,
            dto.CanAct);
    }
}

/// <summary>Builds the one-line text of an alert from its kind token and its ids, never from server text (docs/design/96 sections 5 and 10).</summary>
public static class AlertDisplayLine
{
    private const int _maxIds = 4;
    private const int _maxValue = 24;
    private const int _maxKey = 20;

    // Plain words for the kinds the producers publish today. Any other kind is shown from its own token.
    private static readonly Dictionary<string, string> _known = new(StringComparer.Ordinal)
    {
        ["council.escalation"] = "Council vote escalated to you",
        ["ward.admission"] = "Agent admitted to the Psych Ward",
        ["kodo.health"] = "Health state changed",
    };

    /// <summary>The line: plain words for the kind, then up to four ids as <c>key value</c>, in key order. Values are cleaned and shortened.</summary>
    public static string Build(string kind, IReadOnlyDictionary<string, string>? ids)
    {
        var words = Words(kind);
        if (ids is null || ids.Count == 0)
        {
            return words;
        }

        var parts = ids.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Take(_maxIds)
            .Select(p => $"{Clean(p.Key.Replace('_', ' '), _maxKey)} {Clean(p.Value, _maxValue)}".Trim());
        // Plain copy (doc 101 section 1.1): the words, then the ids as a comma list, never joined with middle dots.
        var line = words + ": " + string.Join(", ", parts);
        return ids.Count > _maxIds ? line + ", and " + (ids.Count - _maxIds).ToString(CultureInfo.InvariantCulture) + " more" : line;
    }

    /// <summary>The plain words for a kind token: a known phrase, or the token spelled out (<c>kodo.burn_rate</c> becomes "Kodo burn rate").</summary>
    public static string Words(string kind)
    {
        if (string.IsNullOrWhiteSpace(kind))
        {
            return "Alert";
        }

        if (_known.TryGetValue(kind, out var known))
        {
            return known;
        }

        var spelled = Clean(kind.Replace('.', ' ').Replace('_', ' ').Replace('-', ' '), 48);
        return spelled.Length == 0 ? "Alert" : char.ToUpperInvariant(spelled[0]) + spelled[1..];
    }

    // Control characters and line breaks become spaces; a long value is cut and marked, so an id can never push a line off screen.
    private static string Clean(string value, int max)
    {
        var sb = new StringBuilder(Math.Min(value.Length, max + 1));
        foreach (var c in value)
        {
            sb.Append(char.IsControl(c) ? ' ' : c);
        }

        var text = sb.ToString().Trim();
        return text.Length <= max ? text : text[..max] + "…";
    }
}
