namespace Bazaar.Server.Vms.Reconciliation;

/// <summary>
/// Appends audit entries for the VM component. The production writer is <c>PgAuditWriter</c> in <c>Bazaar.Server.Vms.Postgres</c>. Entries are append-only:
/// there is no update or delete.
/// </summary>
public interface IAuditWriter
{
    Task WriteAsync(AuditRecord record, CancellationToken ct);
}
