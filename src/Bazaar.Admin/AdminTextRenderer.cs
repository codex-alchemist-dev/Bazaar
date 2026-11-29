using Bazaar.Server.Setup;
using Cdax.Setup;

namespace Bazaar.Admin;

/// <summary>
/// Plain text output (doc 45 section 1.7): one fact per line, in order, with no colour and no box drawing, so a screen reader
/// reads it straight through.
/// </summary>
internal static class AdminTextRenderer
{
    public static void Write(SetupReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"Command: {CommandText(report.Command)}");
        writer.WriteLine($"Result: {ResultText(report.Result)} (exit {report.ExitCode})");
        if (report.CurrentState == SetupOrchestrator.EmptyState)
        {
            writer.WriteLine("Current state: empty install. No state reader is built yet, so every planned value is compared with nothing.");
        }

        writer.WriteLine(report.PlanHash is null
            ? "Plan hash: not computed, because the file has errors."
            : $"Plan hash: {report.PlanHash}");

        if (report.Outcome == SetupOrchestrator.ApplyUnavailableOutcome)
        {
            // The gate's reason is one plain line, not a key-and-rule issue.
            writer.WriteLine(SetupOrchestrator.ApplyUnavailableMessage);
        }
        else if (report.Issues.Count == 0)
        {
            writer.WriteLine("Issues: none.");
        }

        if (report.Outcome != SetupOrchestrator.ApplyUnavailableOutcome)
        {
            foreach (var issue in report.Issues)
            {
                var label = issue.Severity == "hold" ? "Hold" : "Error";
                writer.WriteLine($"{label} at {issue.Path}: {issue.Message}");
            }
        }

        if (report.Command == "dry-run")
        {
            writer.WriteLine(report.PlanHash is null ? "Changes: not computed." : $"Changes: {report.Changes.Count}");
            foreach (var change in report.Changes)
            {
                writer.WriteLine(ChangeLine(change));
            }

            WriteUnapplied(report, writer, "An apply would be held");
            writer.WriteLine("Writes: none.");
        }

        if (report.Command == "apply" && report.Outcome == SetupOrchestrator.UnappliedSectionsOutcome)
        {
            WriteUnapplied(report, writer, "Held");
            writer.WriteLine("Applied steps: none.");
        }
        else if (report.Command == "apply" && report.Outcome != SetupOrchestrator.ApplyUnavailableOutcome)
        {
            writer.WriteLine(report.AppliedSteps.Count == 0
                ? "Applied steps: none."
                : $"Applied steps: {string.Join(", ", report.AppliedSteps)}");
        }
    }

    private static void WriteUnapplied(SetupReport report, TextWriter writer, string lead)
    {
        if (report.UnappliedSections.Count == 0)
        {
            return;
        }

        writer.WriteLine($"{lead}: no registered step applies these plan sections (unapplied_sections): {string.Join(", ", SetupPlanSections.Describe(SetupPlanSections.ByIds(report.UnappliedSections)))}.");
    }

    /// <summary>
    /// The plain text of <c>kodo verify</c>: the result, the score, one line per check with its remediation, the amber items to
    /// acknowledge, then the loader's issues. The command reads only, so it ends with "Writes: none."
    /// </summary>
    public static void WriteVerify(KodoVerifyReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine("Command: kodo verify");
        writer.WriteLine($"Result: {VerifyResultText(report.Result)} (exit {report.ExitCode})");
        writer.WriteLine(report.PlanHash is null
            ? "Plan hash: not computed, because the file has errors."
            : $"Plan hash: {report.PlanHash}");
        writer.WriteLine(report.Score is null
            ? "Score: not computed, because the file has errors."
            : $"Score: {report.Score} of 100");

        foreach (var check in report.Checks)
        {
            writer.WriteLine($"Check {check.Id} ({check.Title}): {CheckStatusText(check.Status)}. {check.Message}");
            if (check.Remediation is not null)
            {
                writer.WriteLine($"Remediation for {check.Id}: {check.Remediation}");
            }
        }

        if (report.AmberItems.Count == 0)
        {
            writer.WriteLine(report.Checks.Count == 0 ? "Amber items: not computed." : "Amber items needing acknowledgement: none.");
        }
        else
        {
            writer.WriteLine($"Amber items needing acknowledgement: {report.AmberItems.Count}. Each one must be acknowledged to complete setup.");
            foreach (var id in report.AmberItems)
            {
                var check = report.Checks.Single(row => row.Id == id);
                writer.WriteLine($"Amber item {id}: {check.Title}");
            }
        }

        if (report.Issues.Count == 0)
        {
            writer.WriteLine("Issues: none.");
        }

        foreach (var issue in report.Issues)
        {
            var label = issue.Severity == "hold" ? "Hold" : "Error";
            writer.WriteLine($"{label} at {issue.Path}: {issue.Message}");
        }

        writer.WriteLine("Writes: none.");
    }

    private static string CheckStatusText(string status) => status switch
    {
        "green" => "green",
        "amber" => "amber",
        "red" => "red",
        _ => "not evaluated",
    };

    private static string VerifyResultText(string result) => result switch
    {
        "green" => "green, every check passed",
        "amber" => "amber, held for acknowledgement",
        "red" => "red, setup cannot be marked complete",
        _ => "invalid input",
    };

    private static string ChangeLine(SetupReportChange change) => change.Kind switch
    {
        "create" => $"Create {change.Path} = {change.Planned}",
        "update" => $"Update {change.Path}: from {change.Current} to {change.Planned}",
        _ => $"Remove {change.Path} (was {change.Current})",
    };

    private static string CommandText(string command) => command switch
    {
        "validate" => "setup validate",
        "dry-run" => "setup --dry-run",
        "apply" => "setup apply",
        _ => "usage error",
    };

    private static string ResultText(string result) => result switch
    {
        "valid" => "valid, with no errors or holds",
        "invalid-input" => "invalid input",
        "held" => "held, so nothing was changed",
        "applied" => "applied",
        "apply-failed-rolled-back" => "apply failed and was rolled back",
        _ => result,
    };
}
