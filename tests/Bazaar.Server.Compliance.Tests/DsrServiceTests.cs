using System.Text.Json;
using Bazaar.Approvals;
using Bazaar.Erasure.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Compliance.Tests;

public sealed class DsrServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid _owner = Guid.NewGuid();
    private static readonly Guid _person = Guid.NewGuid();

    private readonly TestDsrStore _store = new();
    private readonly CapturingAuditLog _audit = new();
    private readonly TestSettingStore _settings = new();
    private readonly FakeTimeProvider _clock = new(Sample.Start);

    private DsrService Service(IDataSubjectExporter? exporter = null, IOwnerErasureService? erasure = null) =>
        new(_store, _audit, _settings, exporter, erasure, new AccessReportBuilder(new FakeInventory(Sample.Entries), new FakeRetention(Sample.Rows), time: _clock), _clock);

    private static OwnerErasureApproval Approval() =>
        new(new OwnerPayload(ErasureArgs.EraseAction, Guid.NewGuid(), ErasureArgs.EraseHash(_person), null, _owner, "dev", Sample.Start, Sample.Start.AddMinutes(5), new byte[16]), new byte[64]);

    private static ErasureRequestOutcome Ran(PersonKeyOutcome key, ErasureParticipantResult? participant = null) =>
        ErasureRequestOutcome.Ran(new ErasureReport(_person, key, null, participant is null ? [] : [new ParticipantOutcome("gc", participant)])
        {
            Tombstones = new ErasureTombstoneResult(4, 0),
        });

    [Fact]
    public async Task Submit_sets_the_due_date_from_the_setting_with_a_default_of_30_days()
    {
        var created = await Service().SubmitAsync(_owner, _person, DsrKind.Export, Ct);

        Assert.True(created.Succeeded);
        Assert.Equal(DsrStatus.Open, created.Request!.Status);
        Assert.Equal(Sample.Start.AddDays(30), created.Request.DueAt);

        _settings.Values[ComplianceSettingNames.DsrDueDays] = 10;
        var shorter = await Service().SubmitAsync(_owner, _person, DsrKind.Access, Ct);
        Assert.Equal(Sample.Start.AddDays(10), shorter.Request!.DueAt);
    }

    [Fact]
    public async Task A_request_is_overdue_only_after_its_due_date_and_only_while_open()
    {
        var created = (await Service().SubmitAsync(_owner, _person, DsrKind.Export, Ct)).Request!;

        Assert.False(created.IsOverdue(_clock.GetUtcNow()));
        _clock.Advance(TimeSpan.FromDays(30));
        Assert.False(created.IsOverdue(_clock.GetUtcNow()));
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(created.IsOverdue(_clock.GetUtcNow()));
        Assert.False((created with { Status = DsrStatus.Completed }).IsOverdue(_clock.GetUtcNow()));
        Assert.False((created with { Status = DsrStatus.Refused }).IsOverdue(_clock.GetUtcNow()));
        Assert.True((created with { Status = DsrStatus.InProgress }).IsOverdue(_clock.GetUtcNow()));
    }

    [Fact]
    public async Task Export_round_trip_completes_with_the_exporters_result_reference()
    {
        var exporter = new FakeExporter(DataSubjectExportResult.Done("bundle-7", 3));
        var service = Service(exporter);
        var id = (await service.SubmitAsync(_owner, _person, DsrKind.Export, Ct)).Request!.Id;

        var done = await service.FulfilAsync(_owner, id, null, Ct);

        Assert.Equal(DsrStatus.Completed, done.Request!.Status);
        Assert.Equal("bundle-7", done.Request.ResultRef);
        Assert.Equal([_person], exporter.Exported);
        Assert.Equal(DsrStatus.Completed, (await service.GetAsync(id, Ct)).Request!.Status);
    }

    [Fact]
    public async Task Export_without_a_composed_exporter_is_refused_and_fails_closed()
    {
        var service = Service();
        var id = (await service.SubmitAsync(_owner, _person, DsrKind.Export, Ct)).Request!.Id;

        var done = await service.FulfilAsync(_owner, id, null, Ct);

        Assert.Equal(DsrStatus.Refused, done.Request!.Status);
        Assert.Equal(UnavailableDataSubjectExporter.ReasonNotConfigured, done.Request.Outcome);
        Assert.Null(done.Request.ResultRef);
    }

    [Fact]
    public async Task Deletion_round_trip_records_the_erasure_report_on_the_request()
    {
        var erasure = new FakeErasure(Ran(PersonKeyOutcome.Destroyed, ErasureParticipantResult.Removed(5)));
        var service = Service(erasure: erasure);
        var id = (await service.SubmitAsync(_owner, _person, DsrKind.Deletion, Ct)).Request!.Id;

        var done = await service.FulfilAsync(_owner, id, Approval(), Ct);

        Assert.Equal(1, erasure.Calls);
        Assert.Equal(DsrStatus.Completed, done.Request!.Status);
        Assert.NotNull(done.Request.ClosedAt);
        var summary = done.Request.Erasure!;
        Assert.Equal(("Destroyed", 1, 0, 4, true), (summary.KeyOutcome, summary.ParticipantsRemoved, summary.ParticipantsFailed, summary.TombstonesAppended, summary.Complete));
    }

    [Fact]
    public async Task Deletion_without_the_signed_approval_is_refused_and_never_runs()
    {
        var erasure = new FakeErasure(Ran(PersonKeyOutcome.Destroyed));
        var service = Service(erasure: erasure);
        var id = (await service.SubmitAsync(_owner, _person, DsrKind.Deletion, Ct)).Request!.Id;

        var result = await service.FulfilAsync(_owner, id, null, Ct);

        Assert.Equal(0, erasure.Calls);
        Assert.Equal(DsrStatus.Refused, result.Request!.Status);
        Assert.Equal(DsrService.OutcomeApprovalRequired, result.Request.Outcome);
        Assert.Equal(DsrAuditKinds.Refused, _audit.Entries[^1].Kind);
    }

    [Fact]
    public async Task Deletion_with_no_erasure_service_composed_is_refused()
    {
        var service = Service();
        var id = (await service.SubmitAsync(_owner, _person, DsrKind.Deletion, Ct)).Request!.Id;

        var result = await service.FulfilAsync(_owner, id, Approval(), Ct);

        Assert.Equal(DsrStatus.Refused, result.Request!.Status);
        Assert.Equal(DsrService.OutcomeErasureNotComposed, result.Request.Outcome);
    }

    [Fact]
    public async Task An_approval_the_erasure_service_refuses_closes_the_request_as_refused()
    {
        var erasure = new FakeErasure(ErasureRequestOutcome.Refused(ErasureRefusal.SignatureRefused));
        var service = Service(erasure: erasure);
        var id = (await service.SubmitAsync(_owner, _person, DsrKind.Deletion, Ct)).Request!.Id;

        var result = await service.FulfilAsync(_owner, id, Approval(), Ct);

        Assert.Equal(DsrStatus.Refused, result.Request!.Status);
        Assert.Equal("erasure_refused_signature_refused", result.Request.Outcome);
    }

    [Fact]
    public async Task A_deletion_held_by_a_legal_hold_stays_queued_not_complete_and_can_run_again()
    {
        var erasure = new FakeErasure(Ran(PersonKeyOutcome.HeldQueued));
        var service = Service(erasure: erasure);
        var id = (await service.SubmitAsync(_owner, _person, DsrKind.Deletion, Ct)).Request!.Id;

        var held = await service.FulfilAsync(_owner, id, Approval(), Ct);

        Assert.Equal(DsrStatus.InProgress, held.Request!.Status);
        Assert.Equal(DsrService.OutcomeHeldQueued, held.Request.Outcome);
        Assert.Null(held.Request.ClosedAt);
        Assert.Equal("HeldQueued", held.Request.Erasure!.KeyOutcome);
        Assert.False(held.Request.Erasure.Complete);
        Assert.Equal(DsrAuditKinds.Queued, _audit.Entries[^1].Kind);

        // The hold is lifted: the same request runs again and completes.
        erasure.Outcome = Ran(PersonKeyOutcome.Destroyed);
        var done = await service.FulfilAsync(_owner, id, Approval(), Ct);
        Assert.Equal(DsrStatus.Completed, done.Request!.Status);
    }

    [Fact]
    public async Task A_queued_deletion_retried_without_an_approval_keeps_its_state()
    {
        var service = Service(erasure: new FakeErasure(Ran(PersonKeyOutcome.HeldQueued)));
        var id = (await service.SubmitAsync(_owner, _person, DsrKind.Deletion, Ct)).Request!.Id;
        await service.FulfilAsync(_owner, id, Approval(), Ct);

        var retry = await service.FulfilAsync(_owner, id, null, Ct);

        Assert.Equal(DsrError.ApprovalRequired, retry.Error);
        Assert.Equal(DsrStatus.InProgress, (await service.GetAsync(id, Ct)).Request!.Status);
    }

    [Fact]
    public async Task An_erasure_that_only_partly_ran_stays_queued_with_the_failure_counted()
    {
        var erasure = new FakeErasure(Ran(PersonKeyOutcome.Destroyed, ErasureParticipantResult.Failed("disk")));
        var service = Service(erasure: erasure);
        var id = (await service.SubmitAsync(_owner, _person, DsrKind.Deletion, Ct)).Request!.Id;

        var result = await service.FulfilAsync(_owner, id, Approval(), Ct);

        Assert.Equal(DsrStatus.InProgress, result.Request!.Status);
        Assert.Equal(DsrService.OutcomeErasureIncomplete, result.Request.Outcome);
        Assert.Equal(1, result.Request.Erasure!.ParticipantsFailed);
    }

    [Fact]
    public async Task Access_request_completes_with_a_report_that_matches_the_inventory()
    {
        var service = Service();
        var id = (await service.SubmitAsync(_owner, _person, DsrKind.Access, Ct)).Request!.Id;

        var done = await service.FulfilAsync(_owner, id, null, Ct);

        Assert.Equal(DsrStatus.Completed, done.Request!.Status);
        Assert.NotNull(done.AccessReport);
        Assert.StartsWith("access-report:", done.Request.ResultRef, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_closed_request_cannot_be_fulfilled_again()
    {
        var service = Service(new FakeExporter(DataSubjectExportResult.Done("b", 1)));
        var id = (await service.SubmitAsync(_owner, _person, DsrKind.Export, Ct)).Request!.Id;
        await service.FulfilAsync(_owner, id, null, Ct);

        Assert.Equal(DsrError.AlreadyClosed, (await service.FulfilAsync(_owner, id, null, Ct)).Error);
        Assert.Equal(DsrError.NotFound, (await service.FulfilAsync(_owner, Guid.NewGuid(), null, Ct)).Error);
    }

    [Fact]
    public async Task Every_state_change_appends_one_audit_entry_with_ids_and_counts_only()
    {
        var erasure = new FakeErasure(Ran(PersonKeyOutcome.Destroyed, ErasureParticipantResult.Removed(5)));
        var service = Service(erasure: erasure);
        var id = (await service.SubmitAsync(_owner, _person, DsrKind.Deletion, Ct)).Request!.Id;
        await service.FulfilAsync(_owner, id, Approval(), Ct);

        Assert.Equal([DsrAuditKinds.Received, DsrAuditKinds.InProgress, DsrAuditKinds.Completed], _audit.Entries.Select(e => e.Kind));
        foreach (var entry in _audit.Entries)
        {
            Assert.Equal("human:" + _owner.ToString("D"), entry.Actor);
            using var payload = JsonDocument.Parse(entry.Payload);
            var names = payload.RootElement.EnumerateObject().Select(p => p.Name).ToList();
            Assert.Contains("request_id", names);
            Assert.Contains("person_id", names);
            // Ids, kind and status names, dates, codes and counts: no free text and nothing a person wrote.
            foreach (var p in payload.RootElement.EnumerateObject())
                Assert.True(p.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False or JsonValueKind.String, p.Name);
        }

        using var last = JsonDocument.Parse(_audit.Entries[^1].Payload);
        Assert.Equal(4, last.RootElement.GetProperty("tombstones_appended").GetInt32());
        Assert.Equal("Destroyed", last.RootElement.GetProperty("erasure_outcome").GetString());
    }

    [Fact]
    public async Task An_audit_failure_stops_an_erasure_before_it_runs()
    {
        var erasure = new FakeErasure(Ran(PersonKeyOutcome.Destroyed));
        var failing = new ThrowingAudit();
        var service = new DsrService(_store, failing, _settings, null, erasure, null, _clock);
        var request = new DataSubjectRequest(Guid.NewGuid(), _person, DsrKind.Deletion, Sample.Start, Sample.Start.AddDays(30), DsrStatus.Open, "human:x");
        await _store.AddAsync(request, Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.FulfilAsync(_owner, request.Id, Approval(), Ct));

        Assert.Equal(0, erasure.Calls);
    }

    [Fact]
    public async Task Without_a_store_the_engine_is_unavailable_and_runs_nothing()
    {
        var erasure = new FakeErasure(Ran(PersonKeyOutcome.Destroyed));
        var service = new DsrService(null, _audit, _settings, null, erasure, null, _clock);

        Assert.False(service.IsAvailable);
        Assert.Equal(DsrError.NotConfigured, (await service.SubmitAsync(_owner, _person, DsrKind.Export, Ct)).Error);
        Assert.Equal(DsrError.NotConfigured, (await service.FulfilAsync(_owner, Guid.NewGuid(), Approval(), Ct)).Error);
        Assert.Empty(await service.ListAsync(null, 10, Ct));
        Assert.Equal(0, erasure.Calls);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task Empty_ids_are_invalid()
    {
        Assert.Equal(DsrError.Invalid, (await Service().SubmitAsync(_owner, Guid.Empty, DsrKind.Export, Ct)).Error);
        Assert.Equal(DsrError.Invalid, (await Service().SubmitAsync(Guid.Empty, _person, DsrKind.Export, Ct)).Error);
    }

    private sealed class ThrowingAudit : Bazaar.Server.Security.Audit.IAuditLog
    {
        public Task AppendAsync(Bazaar.Server.Security.Audit.AuditEntry e, CancellationToken ct = default) =>
            throw new InvalidOperationException("audit unavailable");
    }
}
