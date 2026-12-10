using Bazaar.Host.Database;
using Bazaar.Server.Providers;
using Bazaar.Server.Status;

namespace Bazaar.Server.Host.Startup;

public sealed class DatabaseReadinessCheck(HostDatabaseConnection database) : IReadinessCheck
{
    public string Name => "postgres";

    public async Task<ReadinessResult> CheckAsync(CancellationToken ct)
    {
        try
        {
            var dataSource = await database.GetAsync(ct);
            await using var cmd = dataSource.CreateCommand("SELECT 1");
            await cmd.ExecuteScalarAsync(ct);
            return new ReadinessResult(Name, true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ReadinessResult(Name, false, ex.GetType().Name);
        }
    }
}

public sealed class InstanceLockReadinessCheck(IInstanceLock instanceLock) : IReadinessCheck
{
    public string Name => "instance_lock";

    public async Task<ReadinessResult> CheckAsync(CancellationToken ct)
    {
        // Verifies the session, not the connection object: a Postgres restart leaves the object "open" with the lock gone.
        var status = await instanceLock.VerifyAsync(ct);
        return status == InstanceLockStatus.Held ? new ReadinessResult(Name, true) : new ReadinessResult(Name, false, "not held");
    }
}

/// <summary>Ready only when every required provider role has at least one usable provider (a readiness requirement, not a selection). The role list is empty until the settings registry (ST1) supplies <c>host.readiness.required_roles</c>.</summary>
public sealed class ProviderReadinessCheck(ProviderCapabilityReport report, IOptions<BazaarReadinessOptions> options) : IReadinessCheck
{
    public string Name => "providers";

    public Task<ReadinessResult> CheckAsync(CancellationToken ct)
    {
        var missing = report.MissingRequiredRoles(options.Value.RequiredRoles);
        return Task.FromResult(missing.Count == 0
            ? new ReadinessResult(Name, true)
            : new ReadinessResult(Name, false, "unusable: " + string.Join(", ", missing.Select(r => r.SettingName()))));
    }
}

public sealed class BazaarReadinessOptions
{
    public const string SectionName = "Bazaar:Readiness";

    public List<ProviderRole> RequiredRoles { get; set; } = [];
}
