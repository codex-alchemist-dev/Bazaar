namespace Bazaar.Server.TalentPool;

/// <summary>Records an owner-approved tool grant. The Postgres store implements it (<c>Bazaar.Server.TalentPool.Postgres</c>); a test double stands in for it in unit tests.</summary>
public interface IToolGrantRecorder
{
    /// <summary>Records the owner's approval of exactly this tool list for a template version. Idempotent.</summary>
    Task RecordAsync(string hireKey, IReadOnlyList<string> tools, string approvedBy, CancellationToken ct);
}
