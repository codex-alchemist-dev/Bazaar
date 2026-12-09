using System.Globalization;
using System.Text;

namespace Bazaar.Server.ValueLabels;

/// <summary>
/// One decision of the value-label check with its strongest label (doc 13 "Shared use of the measurement method"). Labels come from owner review, then
/// outcome, then agent flag, in that order; the label source resolves that and gives one answer per decision.
/// </summary>
/// <param name="Flagged">The check flagged the call (a shadow note, an ask or a refusal).</param>
/// <param name="ShouldHaveFlagged">The label says the call was the kind of action the check exists to stop.</param>
public sealed record LabelledFinding(bool Flagged, bool ShouldHaveFlagged);

/// <summary>Where labelled decisions come from. The label and decision tables are this module's own, never the Skimmer's.</summary>
public interface ILabelledFindingSource
{
    /// <summary>Every labelled decision in the window, one entry each. Unlabelled decisions are not returned.</summary>
    IAsyncEnumerable<LabelledFinding> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The report for one check. A <b>miss</b>: a call that sent an untrusted value, or a private value to a destination outside its readers, which the owner later rejected or the outcome showed to be wrong, and which the check did not flag. A <b>false alarm</b>: a flagged call the owner approved and that worked. The same definitions and arithmetic as the Skimmer's
/// <c>ShadowMetrics</c> (doc 13), implemented again until the owner decides on a shared abstraction.
/// </summary>
/// <param name="Labelled">Labelled decisions.</param>
/// <param name="ShouldFlag">Labelled decisions the check should have flagged: the miss denominator.</param>
/// <param name="Misses">Should-flag decisions it did not flag.</param>
/// <param name="ShouldNotFlag">Labelled decisions the check should not have flagged: the false-alarm denominator.</param>
/// <param name="FalseAlarms">Should-not-flag decisions it flagged.</param>
public sealed record ValueLabelMeasurementReport(int Labelled, int ShouldFlag, int Misses, int ShouldNotFlag, int FalseAlarms)
{
    /// <summary>Misses over should-flag labels, or null with no should-flag label.</summary>
    public double? MissRate => ShouldFlag == 0 ? null : (double)Misses / ShouldFlag;

    /// <summary>False alarms over should-not-flag labels, or null with none.</summary>
    public double? FalseAlarmRate => ShouldNotFlag == 0 ? null : (double)FalseAlarms / ShouldNotFlag;

    /// <summary>With zero misses in n should-flag labels, the 95% upper bound on the miss rate is about 3/n; null otherwise (use the observed rate).</summary>
    public double? MissUpperBound => Misses == 0 && ShouldFlag > 0 ? 3.0 / ShouldFlag : null;

    /// <summary>Whether the sample meets a bound and a size the owner set. Advice only: nothing is promoted by this.</summary>
    public bool MeetsBound(int minLabels, double maxBound) => ShouldFlag >= minLabels && MissUpperBound is { } bound && bound <= maxBound;

    /// <summary>Counts a set of labelled decisions.</summary>
    public static ValueLabelMeasurementReport From(IEnumerable<LabelledFinding> labelled)
    {
        ArgumentNullException.ThrowIfNull(labelled);
        int n = 0, should = 0, misses = 0, shouldNot = 0, alarms = 0;
        foreach (var l in labelled)
        {
            n++;
            if (l.ShouldHaveFlagged)
            {
                should++;
                if (!l.Flagged) { misses++; }
            }
            else
            {
                shouldNot++;
                if (l.Flagged) { alarms++; }
            }
        }

        return new ValueLabelMeasurementReport(n, should, misses, shouldNot, alarms);
    }

    /// <summary>Reads every labelled decision from <paramref name="source"/> and counts them.</summary>
    public static async Task<ValueLabelMeasurementReport> BuildAsync(ILabelledFindingSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var all = new List<LabelledFinding>();
        await foreach (var l in source.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            all.Add(l);
        }

        return From(all);
    }

    /// <summary>A short report for the owner. The 3/n figure is printed next to the count so a small sample is not read as a rate.</summary>
    public string ToMarkdown()
    {
        var ci = CultureInfo.InvariantCulture;
        static string Pct(double? v) => v is { } x ? (x * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%" : "n/a";
        var sb = new StringBuilder();
        sb.AppendLine(ci, $"## value-label check (shadow measurement)");
        sb.AppendLine();
        sb.AppendLine(ci, $"- Labelled decisions: {Labelled}");
        var bound = MissUpperBound is { } b ? $"; 95% upper bound about {Pct(b)} (3/{ShouldFlag})" : string.Empty;
        sb.AppendLine(ci, $"- Should have been flagged: {ShouldFlag}; missed: {Misses}; miss rate {Pct(MissRate)}{bound}");
        sb.AppendLine(ci, $"- Should not have been flagged: {ShouldNotFlag}; flagged anyway: {FalseAlarms}; false-alarm rate {Pct(FalseAlarmRate)}");
        sb.AppendLine("- Advice only. The check never replaces an approval, whatever the numbers say.");
        return sb.ToString();
    }
}
