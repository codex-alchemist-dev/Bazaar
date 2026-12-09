using Bazaar.Server.Retention;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Compliance.Tests;

public sealed class ReportTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset _from = Sample.Start.AddDays(-30);
    private readonly FakeTimeProvider _clock = new(Sample.Start);
    private readonly string _overlayDir = Path.Combine(Path.GetTempPath(), "bazaar-compliance-overlay-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_overlayDir))
            Directory.Delete(_overlayDir, recursive: true);
    }

    private ComplianceReportGenerator Full(TestSettingStore? settings = null, IDsrStore? requests = null) => new(
        new FakeInventory(Sample.Entries), new FakeRetention(Sample.Rows), new FakeProcessors(new ProcessorEntry("Model provider A", "Completions", ["gc_message"])),
        new FakeAuditSummary(), null, null, requests, settings, _clock);

    [Fact]
    public void The_access_report_states_that_agent_and_gc_sealed_columns_are_not_in_a_persons_export()
    {
        var report = new AccessReportBuilder(new FakeInventory(Sample.Entries), new FakeRetention(Sample.Rows), time: _clock).Build();

        var note = Assert.Single(report.ScopeNotes!);
        Assert.Contains("agent-scoped or GC-scoped keys", note, StringComparison.Ordinal);
        Assert.Contains("not part of a person's export", note, StringComparison.Ordinal);
    }

    [Fact]
    public void The_scope_statement_is_present_even_when_no_source_is_composed()
    {
        var report = new AccessReportBuilder(time: _clock).Build();
        Assert.NotEmpty(report.ScopeNotes!);
    }

    [Fact]
    public void Access_report_matches_the_inventory_exactly()
    {
        var report = new AccessReportBuilder(new FakeInventory(Sample.Entries), new FakeRetention(Sample.Rows), new FakeProcessors(new ProcessorEntry("P", "Why", ["identity"])), _clock).Build();

        // Only entries that can hold personal data, grouped by category, with store.field names; nothing else.
        Assert.Equal(["gc_message", "identity"], report.Categories.Select(c => c.Category));
        var gc = report.Categories[0];
        Assert.Equal(["gc_message", "gc_message_version"], gc.Stores);
        Assert.Equal(["gc_message.body", "gc_message.author_ref", "gc_message_version.body"], gc.Fields);
        Assert.Equal(["Group chat history", "Edit history"], gc.Purposes);
        Assert.Equal("kept", gc.Retention);
        var identity = report.Categories[1];
        Assert.Equal(["human.*"], identity.Fields);
        Assert.Equal("365 days, then SoftDeleteThenPurge; soft-delete window 30 days", identity.Retention);
        Assert.DoesNotContain(report.Categories, c => c.Category == "telemetry");
        Assert.True(report.RecipientsConfigured);
        Assert.Equal("P", Assert.Single(report.Recipients).Name);
        Assert.Empty(report.MissingSources);
    }

    [Fact]
    public void Access_report_without_a_processor_registry_says_not_configured_and_lists_no_recipients()
    {
        var report = new AccessReportBuilder(new FakeInventory(Sample.Entries), new FakeRetention(Sample.Rows), new EmptyProcessorRegistry(), _clock).Build();

        Assert.False(report.RecipientsConfigured);
        Assert.Empty(report.Recipients);
        Assert.Contains(AccessReportBuilder.ProcessorSource, report.MissingSources);
    }

    [Fact]
    public void Access_report_without_an_inventory_is_empty_and_names_what_is_missing()
    {
        var report = new AccessReportBuilder(time: _clock).Build();

        Assert.Empty(report.Categories);
        Assert.Contains(AccessReportBuilder.InventorySource, report.MissingSources);
        Assert.Contains(AccessReportBuilder.ProcessorSource, report.MissingSources);
    }

    [Fact]
    public async Task Gdpr_report_renders_inventory_and_retention_with_the_disclaimer_scope_and_range()
    {
        var report = await Full().GenerateAsync("gdpr-ropa", _from, Sample.Start, Ct);

        Assert.NotNull(report);
        Assert.Equal("Generated, not certified. Needs counsel review.", report.Disclaimer);
        Assert.Equal(_from, report.From);
        Assert.Equal(Sample.Start, report.To);
        Assert.Equal(1, report.TemplateVersion);
        Assert.False(string.IsNullOrWhiteSpace(report.Scope));

        var records = report.Sections.Single(s => s.Id == "processing-records");
        Assert.Equal(Sample.Entries.Length, records.Rows.Count);
        Assert.Contains(records.Rows, r => r[0] == "gc_message" && r[1] == "gc_message_version" && r[2] == "body");
        Assert.Contains(records.Rows, r => r[1] == "crash_report" && r[4] == "no");

        var retention = report.Sections.Single(s => s.Id == "retention");
        Assert.Equal(["gc_message", "identity", "telemetry"], retention.Rows.Select(r => r[0]));
        Assert.Equal("kept", retention.Rows[0][1]);

        var recipients = report.Sections.Single(s => s.Id == "recipients");
        Assert.Equal("Model provider A", Assert.Single(recipients.Rows)[0]);

        var audit = report.Sections.Single(s => s.Id == "audit-chain");
        Assert.Contains("Entries in range: 42", audit.Paragraphs);
        Assert.Contains("Chain: verified", audit.Paragraphs);
    }

    [Fact]
    public async Task A_report_lists_every_missing_source_and_marks_its_section()
    {
        var report = await Full().GenerateAsync("gdpr-ropa", _from, Sample.Start, Ct);

        Assert.NotNull(report);
        // The fake composition has no incident log, erasure proofs or request store.
        Assert.Equal(["dsr-store", "erasure-proofs", "incident-log"], report.MissingSources.Order(StringComparer.Ordinal));
        var incidents = report.Sections.Single(s => s.Id == "incidents");
        Assert.True(incidents.SourceMissing);
        Assert.Contains("source not composed: incident-log", incidents.Paragraphs);
        Assert.All(report.Sections.Where(s => !s.SourceMissing), s => Assert.DoesNotContain(s.Paragraphs, p => p.StartsWith("source not composed", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_bare_install_still_produces_a_report_naming_every_source_as_missing()
    {
        var report = await new ComplianceReportGenerator(time: _clock).GenerateAsync("soc2-controls", _from, Sample.Start, Ct);

        Assert.NotNull(report);
        Assert.Equal(7, report.Sections.Count);
        Assert.All(report.Sections, s => Assert.True(s.SourceMissing));
        Assert.Contains("access-reviews", report.MissingSources);
        Assert.Contains("data-inventory", report.MissingSources);
        Assert.Contains("audit-summary", report.MissingSources);
        Assert.Contains("incident-log", report.MissingSources);
        Assert.Contains("erasure-proofs", report.MissingSources);
        Assert.Equal("Generated, not certified. Needs counsel review.", report.Disclaimer);
    }

    [Fact]
    public async Task Soc2_report_covers_access_change_availability_and_confidentiality()
    {
        var report = await Full().GenerateAsync("soc2-controls", _from, Sample.Start, Ct);

        Assert.NotNull(report);
        var ids = report.Sections.Select(s => s.Id).ToList();
        Assert.Contains("access", ids);
        Assert.Contains("change", ids);
        Assert.Contains("availability", ids);
        Assert.Contains("confidentiality", ids);
        var change = report.Sections.Single(s => s.Id == "change");
        Assert.Equal(["compliance", "privacy"], change.Rows.Select(r => r[0]));
    }

    [Fact]
    public async Task Request_handling_counts_come_from_the_store_and_overdue_from_the_clock()
    {
        var store = new TestDsrStore();
        var person = Guid.NewGuid();
        await store.AddAsync(new DataSubjectRequest(Guid.NewGuid(), person, DsrKind.Export, Sample.Start.AddDays(-20), Sample.Start.AddDays(-20).AddDays(10), DsrStatus.Open, "human:x"), Ct);
        await store.AddAsync(new DataSubjectRequest(Guid.NewGuid(), person, DsrKind.Access, Sample.Start.AddDays(-5), Sample.Start.AddDays(25), DsrStatus.Completed, "human:x"), Ct);

        var report = await Full(requests: store).GenerateAsync("gdpr-ropa", _from, Sample.Start, Ct);

        var section = report!.Sections.Single(s => s.Id == "data-subject-requests");
        Assert.Contains("Received in range: 2", section.Paragraphs);
        Assert.Contains("Overdue at generation time: 1", section.Paragraphs);
        Assert.Equal(["Export", "1", "0", "0", "0"], section.Rows.Single(r => r[0] == "Export"));
        Assert.Equal(["Access", "0", "0", "1", "0"], section.Rows.Single(r => r[0] == "Access"));
        Assert.DoesNotContain("dsr-store", report.MissingSources);
    }

    [Fact]
    public async Task An_unknown_template_returns_null_and_a_backwards_range_throws()
    {
        Assert.Null(await Full().GenerateAsync("nope", _from, Sample.Start, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Full().GenerateAsync("gdpr-ropa", Sample.Start, _from, Ct));
        Assert.Equal(["gdpr-ropa", "soc2-controls"], Full().TemplateIds.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task An_operator_overlay_adds_sections_and_notes_but_cannot_change_the_base()
    {
        Directory.CreateDirectory(_overlayDir);
        await File.WriteAllTextAsync(Path.Combine(_overlayDir, "eu-uk.json"), """
            {
              "template": "gdpr-ropa", "overlay": "eu-uk",
              "sections": [
                { "id": "lawful-basis", "title": "Lawful basis", "source": "static", "text": "Operator text." },
                { "id": "retention", "title": "Replacement attempt", "source": "static", "text": "Should be skipped." }
              ],
              "notes": ["Reviewed by counsel on file."],
              "disclaimer": "Certified!"
            }
            """, Ct);
        await File.WriteAllTextAsync(Path.Combine(_overlayDir, "other.json"), """{ "template": "soc2-controls", "overlay": "x", "sections": [] }""", Ct);
        await File.WriteAllTextAsync(Path.Combine(_overlayDir, "broken.json"), "{ not json", Ct);
        var settings = new TestSettingStore();
        settings.Values[ComplianceSettingNames.ReportOverlayDirectory] = _overlayDir;

        var report = await Full(settings).GenerateAsync("gdpr-ropa", _from, Sample.Start, Ct);

        Assert.NotNull(report);
        var baseIds = (await Full().GenerateAsync("gdpr-ropa", _from, Sample.Start, Ct))!.Sections.Select(s => s.Id).ToList();
        Assert.Equal(baseIds, report.Sections.Take(baseIds.Count).Select(s => s.Id));
        var lawful = report.Sections.Single(s => s.Id == "lawful-basis");
        Assert.Equal("Lawful basis (overlay: eu-uk)", lawful.Title);
        Assert.Contains("Operator text.", lawful.Paragraphs);
        Assert.Contains("Reviewed by counsel on file.", report.Sections.Single(s => s.Id == "overlay-eu-uk-notes").Paragraphs);
        Assert.NotEqual("Replacement attempt", report.Sections.Single(s => s.Id == "retention").Title);
        Assert.Equal("Generated, not certified. Needs counsel review.", report.Disclaimer);
        Assert.Contains("overlay 'eu-uk' merged (2 sections)", report.Overlays);
        Assert.Contains("overlay 'eu-uk' section 'retention' skipped: id already used", report.Overlays);
        Assert.Contains("overlay file 'broken.json' skipped: invalid", report.Overlays);
        Assert.DoesNotContain(report.Overlays, o => o.Contains("'x'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_missing_overlay_directory_is_noted_and_does_not_stop_the_report()
    {
        var settings = new TestSettingStore();
        settings.Values[ComplianceSettingNames.ReportOverlayDirectory] = _overlayDir;

        var report = await Full(settings).GenerateAsync("gdpr-ropa", _from, Sample.Start, Ct);

        Assert.NotNull(report);
        Assert.Contains("overlay directory not found; no overlays merged", report.Overlays);
    }
}
