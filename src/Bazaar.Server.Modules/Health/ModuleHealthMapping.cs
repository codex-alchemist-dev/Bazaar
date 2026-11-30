using Cdax.Kodo.Modules;

namespace Bazaar.Server.Modules.Health;

/// <summary>
/// Maps the one health contract's results (doc 46 section 10.1: <see cref="HealthResult"/>) onto the roll-up vocabulary the
/// host aggregates and propagates (<see cref="ModuleHealthCheck"/>). Pass is Healthy, Warn is Degraded, Fail is Failing and Unknown
/// is Unknown, so an unknown never counts as healthy.
/// </summary>
public static class ModuleHealthMapping
{
    /// <summary>The roll-up status of a contract status.</summary>
    public static ModuleHealthStatus ToStatus(HealthStatus status) => status switch
    {
        HealthStatus.Pass => ModuleHealthStatus.Healthy,
        HealthStatus.Warn => ModuleHealthStatus.Degraded,
        HealthStatus.Fail => ModuleHealthStatus.Failing,
        _ => ModuleHealthStatus.Unknown,
    };

    /// <summary>The roll-up check of a contract result. A null result is Unknown, never healthy.</summary>
    public static ModuleHealthCheck ToCheck(HealthResult? result, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return result is null
            ? new ModuleHealthCheck(ModuleHealthStatus.Unknown, "the health contract returned no result", time.GetUtcNow())
            : new ModuleHealthCheck(ToStatus(result.Status), result.Reason ?? string.Empty, time.GetUtcNow());
    }

    /// <summary>The roll-up check of a self-test result. A self-test that left residue is Failing (doc 46 section 10.2).</summary>
    public static ModuleHealthCheck ToCheck(SelfTestResult? result, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        if (result is null)
        {
            return new ModuleHealthCheck(ModuleHealthStatus.Unknown, "the health contract returned no self-test result", time.GetUtcNow());
        }

        return result.LeftNoResidue
            ? new ModuleHealthCheck(ToStatus(result.Status), result.Reason ?? string.Empty, time.GetUtcNow())
            : new ModuleHealthCheck(ModuleHealthStatus.Failing, "residue", time.GetUtcNow());
    }
}
