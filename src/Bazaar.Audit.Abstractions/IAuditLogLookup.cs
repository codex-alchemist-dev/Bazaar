namespace Bazaar.Server.Security.Audit;

/// <summary>
/// Reads one row back out of the audit chain by kind and one payload field. Only the audit module reads <c>audit_log</c>, so a consumer that
/// has to remember something it wrote there (the sealed-storage anchor, doc 61) goes through this port instead of its own SQL.
/// </summary>
public interface IAuditLogLookup
{
    /// <summary>
    /// The newest row whose kind is one of <paramref name="kinds"/> and whose payload has <paramref name="payloadField"/> (a top-level text
    /// field) equal to <paramref name="payloadValue"/>, or <c>null</c> when none.
    /// </summary>
    Task<AuditRecord?> FindLatestAsync(IReadOnlyList<string> kinds, string payloadField, string payloadValue, CancellationToken ct = default);
}
