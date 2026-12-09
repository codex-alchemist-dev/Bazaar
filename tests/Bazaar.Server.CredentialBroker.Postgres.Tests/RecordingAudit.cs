using System.Data.Common;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.CredentialBroker.Postgres.Tests;

/// <summary>A transactional audit log that records entries in memory (the real one needs the audit schema).</summary>
internal sealed class RecordingAudit : ITransactionalAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        Entries.Add(e);
        return Task.CompletedTask;
    }

    public Task AppendInTransactionAsync(DbConnection conn, DbTransaction tx, AuditEntry e, CancellationToken ct = default) => AppendAsync(e, ct);
}
