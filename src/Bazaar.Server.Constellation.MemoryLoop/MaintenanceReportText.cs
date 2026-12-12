using System.Globalization;
using System.Text;
using Bazaar.Server.Constellation.Memory.Consolidation;

namespace Bazaar.Server.Constellation.MemoryLoop;

/// <summary>
/// The text of the maintenance report posted in the agent's home GC (docs/design/08-memory-system.md section 7.1 item 5). Composed from the report's
/// facts by the server. The model's own summary is added last, quoted line by line under a label that says it is data, so it never reads as the
/// message's own words. Pure.
/// </summary>
internal static class MaintenanceReportText
{
    private const int _maxRejectedListed = 5;
    private const int _maxModelChars = 1000;

    /// <summary>True when the run did nothing worth a message: it found no episodes to read and none were left out.</summary>
    public static bool IsQuiet(ConsolidationReport report) =>
        report is { Status: ConsolidationStatus.Completed, EpisodeCount: 0, QuarantinedExcluded: 0 };

    /// <summary>Composes the message.</summary>
    public static string Compose(ConsolidationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var text = new StringBuilder();
        text.Append("Memory consolidation: ").Append(Headline(report)).Append('\n');
        text.Append("Episodes read: ").Append(report.EpisodeCount.ToString(CultureInfo.InvariantCulture));
        if (report.QuarantinedExcluded > 0)
        {
            text.Append(" (").Append(report.QuarantinedExcluded.ToString(CultureInfo.InvariantCulture)).Append(" quarantined, left out)");
        }

        text.Append(". Operations: ")
            .Append(report.AcceptedCount.ToString(CultureInfo.InvariantCulture)).Append(" accepted, ")
            .Append(report.Rejected.Count.ToString(CultureInfo.InvariantCulture)).Append(" rejected.\n");
        text.Append(report.CommitSha is { Length: > 0 } sha ? "Commit: " + (sha.Length > 12 ? sha[..12] : sha) + "." : "No commit.")
            .Append(" Tokens: ").Append(report.TokensUsed.ToString(CultureInfo.InvariantCulture))
            .Append(report.TokensEstimated ? " (estimated)." : ".").Append('\n');

        foreach (var rejected in report.Rejected.Take(_maxRejectedListed))
        {
            text.Append("Rejected #").Append(rejected.Index.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(rejected.Op)
                .Append(": ").Append(string.Join(", ", rejected.Reasons)).Append('\n');
        }

        if (report.Rejected.Count > _maxRejectedListed)
        {
            text.Append("and ").Append((report.Rejected.Count - _maxRejectedListed).ToString(CultureInfo.InvariantCulture)).Append(" more rejected.\n");
        }

        if (report.Status != ConsolidationStatus.Completed && !string.IsNullOrEmpty(report.Detail))
        {
            text.Append("Reason: ").Append(report.Detail).Append('\n');
        }

        if (report.Status == ConsolidationStatus.Completed && !string.IsNullOrWhiteSpace(report.MaintenanceReport))
        {
            var model = report.MaintenanceReport.Trim();
            if (model.Length > _maxModelChars)
            {
                model = model[.._maxModelChars] + "...";
            }

            text.Append("Written by the consolidation model, quoted as data:\n");
            foreach (var line in model.Split('\n'))
            {
                text.Append("> ").Append(line.TrimEnd('\r')).Append('\n');
            }
        }

        return text.ToString().TrimEnd('\n');
    }

    private static string Headline(ConsolidationReport report) => report.Status switch
    {
        ConsolidationStatus.Completed when report.AcceptedCount > 0 => "done, notes committed.",
        ConsolidationStatus.Completed => "done, nothing to change.",
        ConsolidationStatus.SkippedLocked => "skipped, another run holds the lock.",
        ConsolidationStatus.CapExceeded => "stopped at its time or token cap; nothing committed, the episodes stay for the next run.",
        ConsolidationStatus.MalformedOutput => "stopped, the model reply was not usable; nothing committed.",
        ConsolidationStatus.GatewayFailed => "stopped, the model call failed; nothing committed.",
        ConsolidationStatus.CommitFailed => "stopped, the commit failed; the episodes stay for the next run.",
        _ => "ended.",
    };
}
