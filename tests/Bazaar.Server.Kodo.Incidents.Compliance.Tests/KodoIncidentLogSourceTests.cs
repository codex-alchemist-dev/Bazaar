using Bazaar.Server.Compliance;
using Bazaar.Server.Kodo.Incidents;
using Bazaar.Server.Kodo.Incidents.Compliance;
using Bazaar.Server.Kodo.Incidents.Postgres;
using Cdax.Core;
using Cdax.Kodo.Incidents;
using Cdax.Kodo.Responder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Kodo.Incidents.Compliance.Tests;

public sealed class KodoIncidentLogSourceTests
{
    private static readonly DateTimeOffset _from = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _until = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static IncidentRecord Incident(long n, DateTimeOffset openedAt, AlertSeverity severity, IncidentPhase phase, string title = "Data disk full") => new(
        IncidentRecord.CurrentVersion, n, IncidentRecord.IdFor(n), severity, IncidentTrigger.CriticalProbeRed, "host.disk.free:data", title, Principal.System("kodo"), "auto_trigger",
        openedAt, phase, ["host"], [], [], [], Path(phase, openedAt), true, phase == IncidentPhase.Closed, null, 0, openedAt, 1);

    // The codec checks the transition chain, so a fixture in a later phase carries the steps that lead to it.
    private static List<IncidentTransition> Path(IncidentPhase phase, DateTimeOffset at)
    {
        IncidentPhase[] order = [IncidentPhase.Opened, IncidentPhase.Frozen, IncidentPhase.Investigating, IncidentPhase.Recovering, IncidentPhase.Resolved, IncidentPhase.Closed];
        var list = new List<IncidentTransition>();
        for (var i = 1; i <= Array.IndexOf(order, phase); i++)
            list.Add(new IncidentTransition(i - 1, order[i - 1], order[i], at.AddMinutes(i), Principal.System("kodo"), "step", null));
        return list;
    }

    private static IncidentLogEntry Entry(long n, DateTimeOffset openedAt, AlertSeverity severity, IncidentPhase phase, string title = "t") =>
        new(openedAt, severity.ToString(), phase is not (IncidentPhase.Resolved or IncidentPhase.Closed));

    private sealed class FakeReader(params IncidentLogEntry[] records) : IIncidentLogReader
    {
        public async IAsyncEnumerable<IncidentLogEntry> ReadAllAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (var r in records)
                yield return await Task.FromResult(r);
        }
    }

    [Fact]
    public async Task Counts_total_open_and_by_severity()
    {
        var source = new KodoIncidentLogSource(new FakeReader(
            Entry(1, _from.AddDays(1), AlertSeverity.Critical, IncidentPhase.Closed),
            Entry(2, _from.AddDays(2), AlertSeverity.Critical, IncidentPhase.Investigating),
            Entry(3, _from.AddDays(3), AlertSeverity.Warning, IncidentPhase.Resolved),
            Entry(4, _from.AddDays(4), AlertSeverity.Warning, IncidentPhase.Frozen),
            Entry(5, _from.AddDays(5), AlertSeverity.Info, IncidentPhase.Recovering)));

        var s = await source.SummariseAsync(_from, _until, Ct);

        Assert.Equal(5, s.Total);
        Assert.Equal(3, s.Open);
        Assert.Equal(2, s.BySeverity["Critical"]);
        Assert.Equal(2, s.BySeverity["Warning"]);
        Assert.Equal(1, s.BySeverity["Info"]);
    }

    [Fact]
    public async Task From_is_inclusive_and_until_is_exclusive()
    {
        var source = new KodoIncidentLogSource(new FakeReader(
            Entry(1, _from.AddTicks(-1), AlertSeverity.Info, IncidentPhase.Opened),
            Entry(2, _from, AlertSeverity.Info, IncidentPhase.Opened),
            Entry(3, _until.AddTicks(-1), AlertSeverity.Info, IncidentPhase.Opened),
            Entry(4, _until, AlertSeverity.Info, IncidentPhase.Opened)));

        var s = await source.SummariseAsync(_from, _until, Ct);

        Assert.Equal(2, s.Total);
        Assert.Equal(2, s.Open);
    }

    [Fact]
    public async Task An_empty_log_gives_zero_counts()
    {
        var s = await new KodoIncidentLogSource(new FakeReader()).SummariseAsync(_from, _until, Ct);

        Assert.Equal(0, s.Total);
        Assert.Equal(0, s.Open);
        Assert.Empty(s.BySeverity);
    }

    [Fact]
    public async Task The_summary_carries_no_titles_causes_or_openers()
    {
        var source = new KodoIncidentLogSource(new FakeReader(Entry(1, _from.AddDays(1), AlertSeverity.Critical, IncidentPhase.Opened, "SECRET-TITLE-alice@example.test")));

        var s = await source.SummariseAsync(_from, _until, Ct);

        var text = string.Join('|', s.BySeverity.Select(kv => kv.Key + kv.Value)) + s.Total + s.Open;
        Assert.DoesNotContain("SECRET", text, StringComparison.Ordinal);
        Assert.Equal(["Critical"], s.BySeverity.Keys);
    }

    [Fact]
    public async Task A_failing_reader_fails_the_report_section_instead_of_giving_wrong_counts()
    {
        var generator = new ComplianceReportGenerator(incidents: new KodoIncidentLogSource(new ThrowingReader()));

        var report = await generator.GenerateAsync("soc2-controls", _from, _until, Ct);

        Assert.NotNull(report);
        Assert.Contains("incidents", report.MissingSources);
        Assert.DoesNotContain(report.Sections.SelectMany(s => s.Paragraphs), l => l.StartsWith("Incidents opened in range", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_generator_renders_the_counts_in_the_incident_section()
    {
        var source = new KodoIncidentLogSource(new FakeReader(Entry(1, _from.AddDays(1), AlertSeverity.Critical, IncidentPhase.Opened)));
        var report = await new ComplianceReportGenerator(incidents: source).GenerateAsync("soc2-controls", _from, _until, Ct);

        Assert.NotNull(report);
        Assert.DoesNotContain("incident-log", report.MissingSources);
        Assert.Contains(report.Sections.SelectMany(s => s.Paragraphs), l => l == "Incidents opened in range: 1");
    }

    [Fact]
    public async Task Without_the_module_the_incident_log_stays_not_composed()
    {
        var report = await new ComplianceReportGenerator().GenerateAsync("soc2-controls", _from, _until, Ct);

        Assert.NotNull(report);
        Assert.Contains("incident-log", report.MissingSources);
    }

    [Fact]
    public void The_component_registers_the_port_and_resolves_it()
    {
        var services = new ServiceCollection();
        new KodoIncidentsComplianceComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddSingleton<IIncidentLogReader>(new FakeReader());
        using var provider = services.BuildServiceProvider();

        Assert.IsType<KodoIncidentLogSource>(provider.GetRequiredService<IIncidentLogSource>());
    }

    [Fact]
    public void The_postgres_provider_supplies_the_reader()
    {
        var services = new ServiceCollection();
        services.AddBazaarKodoIncidentsPostgres();
        using var provider = services.BuildServiceProvider();

        // Resolving the reader does not need a data source yet; it is taken on first read.
        Assert.IsType<Bazaar.Server.Kodo.Incidents.Postgres.PgIncidentLogReader>(provider.GetRequiredService<IIncidentLogReader>());
    }

    private sealed class ThrowingReader : IIncidentLogReader
    {
        public async IAsyncEnumerable<IncidentLogEntry> ReadAllAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            throw new IOException("An incident record could not be parsed.");
#pragma warning disable CS0162
            yield break;
#pragma warning restore CS0162
        }
    }
}
