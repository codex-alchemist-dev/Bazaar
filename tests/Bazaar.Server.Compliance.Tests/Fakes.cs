using System.Text.Json;
using Bazaar.Erasure.Abstractions;
using Bazaar.Server.Retention;
using Bazaar.Server.Security.Audit;
using Cdax.Settings;

namespace Bazaar.Server.Compliance.Tests;

/// <summary>Test-only in-memory request store. Production composes the Postgres store; there is no in-memory store outside tests.</summary>
public sealed class TestDsrStore : IDsrStore
{
    private readonly Dictionary<Guid, DataSubjectRequest> _rows = [];

    public Task AddAsync(DataSubjectRequest request, CancellationToken ct = default)
    {
        _rows.Add(request.Id, request);
        return Task.CompletedTask;
    }

    public Task<DataSubjectRequest?> GetAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_rows.GetValueOrDefault(id));

    public Task<bool> TryUpdateAsync(DataSubjectRequest request, DsrStatus expectedStatus, CancellationToken ct = default)
    {
        if (!_rows.TryGetValue(request.Id, out var current) || current.Status != expectedStatus)
            return Task.FromResult(false);
        _rows[request.Id] = request;
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<DataSubjectRequest>> ListAsync(DsrStatus? status, int limit, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<DataSubjectRequest>>([.. _rows.Values.Where(r => status is null || r.Status == status).OrderByDescending(r => r.ReceivedAt).Take(limit)]);

    public Task<IReadOnlyList<DataSubjectRequest>> ListReceivedAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<DataSubjectRequest>>([.. _rows.Values.Where(r => r.ReceivedAt >= from && r.ReceivedAt < until).OrderBy(r => r.ReceivedAt)]);
}

public sealed class CapturingAuditLog : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        Entries.Add(e);
        return Task.CompletedTask;
    }
}

/// <summary>Returns the stored value for a key, or the key's default.</summary>
public sealed class TestSettingStore : ISettingStore
{
    public Dictionary<string, object> Values { get; } = [];

    public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
        Task.FromResult(Values.TryGetValue(key.Name, out var v) ? (T)v : key.Default);

    public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

public sealed class FakeExporter(DataSubjectExportResult result) : IDataSubjectExporter
{
    public List<Guid> Exported { get; } = [];

    public Task<DataSubjectExportResult> ExportAsync(Guid personId, string actor, CancellationToken ct = default)
    {
        Exported.Add(personId);
        return Task.FromResult(result);
    }
}

public sealed class FakeErasure(ErasureRequestOutcome outcome) : IOwnerErasureService
{
    public int Calls { get; private set; }

    public ErasureRequestOutcome Outcome { get; set; } = outcome;

    public Task<ErasureRequestOutcome> EraseAsync(Guid owner, Guid personId, OwnerErasureApproval? approval, CancellationToken ct = default)
    {
        Calls++;
        return Task.FromResult(Outcome);
    }
}

public sealed class FakeInventory(params DataInventoryEntry[] entries) : IDataInventory
{
    public IReadOnlyList<DataInventoryEntry> Entries { get; } = entries;
}

public sealed class FakeRetention(params RetentionCategory[] rows) : IRetentionPolicy
{
    public RetentionCategory? Find(string category) => rows.FirstOrDefault(r => r.Category == category);
}

public sealed class FakeProcessors(params ProcessorEntry[] processors) : IProcessorRegistry
{
    public bool IsConfigured => true;

    public IReadOnlyList<ProcessorEntry> Processors { get; } = processors;
}

public sealed class FakeAuditSummary : IAuditSummarySource
{
    public Task<AuditChainSummary> SummariseAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default) =>
        Task.FromResult(new AuditChainSummary(42, true, new Dictionary<string, long> { ["compliance"] = 3, ["privacy"] = 9 }));
}

public static class Sample
{
    public static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    public static readonly DataInventoryEntry[] Entries =
    [
        new("gc_message", "gc_message", ["body", "author_ref"], "Group chat history"),
        new("gc_message", "gc_message_version", ["body"], "Edit history"),
        new("identity", "human", [], "Sign-in identity"),
        new("telemetry", "crash_report", [], "Crash diagnostics", ContainsPersonalData: false),
    ];

    public static readonly RetentionCategory[] Rows =
    [
        new("gc_message", null, TimeSpan.FromDays(30), ErasureMethod.None),
        new("identity", TimeSpan.FromDays(365), TimeSpan.FromDays(30), ErasureMethod.SoftDeleteThenPurge),
        new("telemetry", TimeSpan.FromDays(90), TimeSpan.FromDays(7), ErasureMethod.SoftDeleteThenPurge),
    ];
}
