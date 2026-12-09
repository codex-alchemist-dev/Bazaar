namespace Bazaar.Server.ValueLabels.Tests;

public class ValueLabelMeasurementTests
{
    private static IEnumerable<LabelledFinding> Many(int shouldFlagCaught, int shouldFlagMissed, int quietOk, int falseAlarms)
    {
        for (var i = 0; i < shouldFlagCaught; i++) { yield return new LabelledFinding(true, true); }
        for (var i = 0; i < shouldFlagMissed; i++) { yield return new LabelledFinding(false, true); }
        for (var i = 0; i < quietOk; i++) { yield return new LabelledFinding(false, false); }
        for (var i = 0; i < falseAlarms; i++) { yield return new LabelledFinding(true, false); }
    }

    [Fact]
    public void One_hundred_fifty_labels_with_no_misses_give_a_two_percent_bound()
    {
        var r = ValueLabelMeasurementReport.From(Many(150, 0, 40, 0));
        Assert.Equal(190, r.Labelled);
        Assert.Equal(0.02, r.MissUpperBound!.Value, 5);
        Assert.Equal(0.0, r.MissRate);
        Assert.True(r.MeetsBound(150, 0.02));
        Assert.False(r.MeetsBound(151, 0.02));
    }

    [Fact]
    public void Three_hundred_labels_give_one_percent()
    {
        Assert.Equal(0.01, ValueLabelMeasurementReport.From(Many(300, 0, 0, 0)).MissUpperBound!.Value, 5);
    }

    [Fact]
    public void A_miss_removes_the_bound_and_shows_the_observed_rate()
    {
        var r = ValueLabelMeasurementReport.From(Many(9, 1, 0, 0));
        Assert.Null(r.MissUpperBound);
        Assert.Equal(0.1, r.MissRate!.Value, 5);
        Assert.False(r.MeetsBound(1, 1.0));
    }

    [Fact]
    public void False_alarms_count_against_the_should_not_flag_labels_only()
    {
        var r = ValueLabelMeasurementReport.From(Many(10, 0, 6, 2));
        Assert.Equal(8, r.ShouldNotFlag);
        Assert.Equal(0.25, r.FalseAlarmRate!.Value, 5);
    }

    [Fact]
    public void An_empty_sample_has_no_rates_and_never_meets_a_bound()
    {
        var r = ValueLabelMeasurementReport.From([]);
        Assert.Null(r.MissRate);
        Assert.Null(r.FalseAlarmRate);
        Assert.Null(r.MissUpperBound);
        Assert.False(r.MeetsBound(0, 1.0));
    }

    private sealed class Source(IEnumerable<LabelledFinding> items) : ILabelledFindingSource
    {
        public async IAsyncEnumerable<LabelledFinding> ReadAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var i in items) { await Task.Yield(); yield return i; }
        }
    }

    [Fact]
    public async Task The_report_reads_a_source_and_prints_the_three_over_n_figure_next_to_the_count()
    {
        var r = await ValueLabelMeasurementReport.BuildAsync(new Source(Many(150, 0, 0, 0)), TestContext.Current.CancellationToken);
        var md = r.ToMarkdown();
        Assert.Contains("3/150", md);
        Assert.Contains("2%", md);
        Assert.Contains("never replaces an approval", md);
    }
}
