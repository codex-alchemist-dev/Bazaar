using System.Text.Json;
using Bazaar.Server.Vms.Reconciliation;
using AuditEntry = Bazaar.Server.Security.Audit.AuditEntry;
using IAuditLog = Bazaar.Server.Security.Audit.IAuditLog;

namespace Bazaar.Server.Vms.Tests.Reconciliation;

/// <summary>
/// The VM audit writer as an adapter: it maps each record to one <see cref="AuditEntry"/> on the injected log. No database; the
/// chain and the persistence are the audit log's own concern and are covered by <see cref="PgAuditWriterTests"/>.
/// </summary>
public sealed class PgAuditWriterEntryTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Maps_a_record_to_one_entry_with_the_action_as_kind_and_the_default_actor()
    {
        var log = new FakeAuditLog();
        var writer = new PgAuditWriter(log);
        var subject = Guid.CreateVersion7();

        await writer.WriteAsync(
            new AuditRecord("vm.state_mismatch", subject, """{"recorded":"Stopped","actual":"Running"}""", _at.AddMilliseconds(250)),
            TestContext.Current.CancellationToken);

        var entry = Assert.Single(log.Entries);
        Assert.Equal("vm.state_mismatch", entry.Kind);
        Assert.Equal("vm-component", entry.Actor);
        Assert.Equal(_at.AddMilliseconds(250), entry.Ts);
        Assert.Null(entry.OnBehalfOf);
    }

    [Fact]
    public async Task Payload_is_the_subject_and_detail_object()
    {
        var log = new FakeAuditLog();
        var writer = new PgAuditWriter(log);
        var subject = Guid.CreateVersion7();

        await writer.WriteAsync(
            new AuditRecord("vm.orphan_backend_vm", subject, """{"n":3,"nested":{"ok":true}}""", _at),
            TestContext.Current.CancellationToken);

        using var payload = JsonDocument.Parse(Assert.Single(log.Entries).Payload);
        var root = payload.RootElement;
        Assert.Equal(2, root.EnumerateObject().Count());
        Assert.Equal(subject.ToString(), root.GetProperty("subject").GetString());
        Assert.Equal(3, root.GetProperty("detail").GetProperty("n").GetInt32());
        Assert.True(root.GetProperty("detail").GetProperty("nested").GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Uses_the_actor_given_to_the_constructor()
    {
        var log = new FakeAuditLog();
        var writer = new PgAuditWriter(log, "service:vm-component");

        await writer.WriteAsync(new AuditRecord("vm.backend_error", Guid.CreateVersion7(), "{}", _at), TestContext.Current.CancellationToken);

        Assert.Equal("service:vm-component", Assert.Single(log.Entries).Actor);
    }

    [Fact]
    public async Task Rejects_detail_that_is_not_a_json_object_and_appends_nothing()
    {
        var log = new FakeAuditLog();
        var writer = new PgAuditWriter(log);
        var ct = TestContext.Current.CancellationToken;

        foreach (var detail in new[] { "not json", "", "null" })
            await Assert.ThrowsAsync<ArgumentException>(() =>
                writer.WriteAsync(new AuditRecord("vm.backend_error", Guid.CreateVersion7(), detail, _at), ct));

        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task Rejects_an_empty_action_and_appends_nothing()
    {
        var log = new FakeAuditLog();
        var writer = new PgAuditWriter(log);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            writer.WriteAsync(new AuditRecord("", Guid.CreateVersion7(), "{}", _at), TestContext.Current.CancellationToken));

        Assert.Empty(log.Entries);
    }

    /// <summary>Records every appended entry in memory.</summary>
    private sealed class FakeAuditLog : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }
}
