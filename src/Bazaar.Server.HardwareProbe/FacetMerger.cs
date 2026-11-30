namespace Bazaar.Server.HardwareProbe;

/// <summary>The merged facts, the notes (provider notes plus conflicts) and how the profile was derived.</summary>
public sealed record MergeResult(IReadOnlyList<MergedFact> Facts, IReadOnlyList<ProbeNote> Notes, string Source);

/// <summary>
/// Merges facet claims from every provider into one fact per device and attribute (doc 74 section 5.1). The claim with the highest
/// confidence wins outright. Claims are never averaged and a lower-confidence claim is never a tiebreak. Disagreement is recorded as a
/// <c>claim.conflict</c> note and is not an error. An attribute nobody claimed stays absent: consumers treat that as unknown.
/// </summary>
public static class FacetMerger
{
    /// <summary>The note code for two claims that disagree.</summary>
    public const string ConflictCode = "claim.conflict";

    /// <summary>The profile source when every fact came from the OS and its tools.</summary>
    public const string OsProbeSource = "os_probe";

    /// <summary>The profile source when an operator-supplied report contributed a winning fact (doc 74 section 5.4).</summary>
    public const string WithReportSource = "os_probe+external_report";

    /// <summary>Source prefix the report import provider uses on its claims.</summary>
    public const string ReportSourcePrefix = "report_import.";

    /// <summary>Merges the results of providers, in any order: the outcome does not depend on it.</summary>
    public static MergeResult Merge(IEnumerable<(string ProviderId, FacetResult Result)> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        var notes = new List<ProbeNote>();
        var claims = new List<(string Provider, FacetClaim Claim)>();
        foreach (var (providerId, result) in results.OrderBy(r => r.ProviderId, StringComparer.Ordinal))
        {
            notes.AddRange(result.Notes);
            claims.AddRange(result.Claims.Select(c => (providerId, c)));
        }

        var facts = new List<MergedFact>();
        foreach (var group in claims
                     .GroupBy(c => (c.Claim.DeviceKey, c.Claim.Attribute))
                     .OrderBy(g => g.Key.DeviceKey, StringComparer.Ordinal)
                     .ThenBy(g => g.Key.Attribute, StringComparer.Ordinal))
        {
            var ordered = group
                .OrderByDescending(c => c.Claim.Confidence)
                .ThenBy(c => c.Provider, StringComparer.Ordinal)
                .ThenBy(c => c.Claim.Source, StringComparer.Ordinal)
                .ThenBy(c => c.Claim.Value, StringComparer.Ordinal)
                .ToList();
            var winner = ordered[0].Claim;
            facts.Add(new MergedFact(winner.Kind, winner.DeviceKey, winner.Attribute, winner.Value, winner.Source, winner.Confidence));

            foreach (var loser in ordered.Skip(1).Where(c => c.Claim.Value != winner.Value).Select(c => c.Claim.Source).Distinct(StringComparer.Ordinal))
            {
                // Sources only: a value can be a model string, and a note carries a code and where, never content.
                notes.Add(new ProbeNote(ConflictCode, $"{winner.DeviceKey}/{winner.Attribute}: {winner.Source} over {loser}"));
            }
        }

        var source = facts.Any(f => f.Source.StartsWith(ReportSourcePrefix, StringComparison.Ordinal)) ? WithReportSource : OsProbeSource;
        return new MergeResult(facts, notes, source);
    }
}
