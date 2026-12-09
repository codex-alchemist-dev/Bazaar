using System.Reflection;
using Bazaar.Server.Gc.Postgres;

namespace Bazaar.Server.Tests.Gc.Read;

/// <summary>
/// [PROPOSED] The paged stream reads prefilter messages by "has a version with seq above afterEv" before the page filter and LIMIT.
/// The prefilter is exact: a row passes the page only if its current version has <c>seq &gt; afterEv</c>, and the current version is one of
/// the message's versions. These tests pin the SQL shape and need no database.
/// </summary>
public sealed class PgGcStreamSourceSqlShapeTests
{
    private const string _prefilter = "mm.message_id IN (SELECT pv.message_id FROM gc_message_version pv WHERE pv.gc_id = $1 AND pv.seq > $4)";

    private static string Sql(string field) =>
        (string)typeof(PgGcStreamSource).GetField(field, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

    [Theory]
    [InlineData("_readSql")]
    [InlineData("_contextReadSql")]
    public void The_paged_reads_prefilter_the_message_source_before_the_page_filter_and_limit(string field)
    {
        var sql = Sql(field);
        var prefilter = sql.IndexOf(_prefilter, StringComparison.Ordinal);
        Assert.True(prefilter >= 0, "prefilter missing");
        // Inside the message source (before the current-version join), and the page's own filter is unchanged.
        Assert.True(prefilter < sql.IndexOf("CROSS JOIN LATERAL", StringComparison.Ordinal));
        Assert.Contains("WHERE (cur.first_seq > $2 OR cur.ev > $3) AND cur.ev > $4 ORDER BY cur.ev LIMIT $5", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void The_context_read_keeps_a_quarantine_predicate_next_to_the_prefilter()
    {
        var sql = Sql("_contextReadSql");
        Assert.Contains("quarantine", sql, StringComparison.OrdinalIgnoreCase);
        Assert.True(sql.IndexOf("quarantine", StringComparison.OrdinalIgnoreCase) > sql.IndexOf(_prefilter, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("_tailSql")]
    [InlineData("_contextTailSql")]
    [InlineData("_historySql")]
    public void The_tail_and_history_reads_are_not_prefiltered(string field)
    {
        Assert.DoesNotContain("pv.seq", Sql(field), StringComparison.Ordinal);
    }
}
