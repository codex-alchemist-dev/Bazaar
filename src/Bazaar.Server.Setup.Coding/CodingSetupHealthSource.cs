using Bazaar.Server.WebAdmin;
using Cdax.Status;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Setup.Coding;

/// <summary>
/// The admin health row <c>coding-setup</c>: healthy when the harness is off or fully configured, degraded when it is enabled but the
/// repository or the noreply address is missing. The host's own <c>coding-harness</c> row reports the other half, whether every port is bound.
/// </summary>
public sealed class CodingSetupHealthSource(IConfiguration configuration) : IAdminHealthSource
{
    /// <summary>The check name.</summary>
    public const string Name = CodingSetupContract.HealthCheckName;

    /// <inheritdoc />
    public Task<IReadOnlyList<HealthCheck>> GetAsync(CancellationToken ct = default)
    {
        HealthCheck check;
        if (!bool.TryParse(configuration[CodingSetupContract.EnabledConfigKey], out var enabled) || !enabled)
        {
            check = new HealthCheck(Name, HealthState.Healthy, "The coding harness is off.");
        }
        else
        {
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(configuration[CodingSetupContract.RepoConfigKey]))
            {
                missing.Add(CodingSetupContract.RepoConfigKey);
            }

            if (string.IsNullOrWhiteSpace(configuration[CodingSetupContract.NoreplyEmailConfigKey]))
            {
                missing.Add(CodingSetupContract.NoreplyEmailConfigKey);
            }

            check = missing.Count == 0
                ? new HealthCheck(Name, HealthState.Healthy, "The coding harness is configured.")
                : new HealthCheck(Name, HealthState.Degraded, "The coding harness is enabled but not configured: " + string.Join(", ", missing) + ".");
        }

        return Task.FromResult<IReadOnlyList<HealthCheck>>([check]);
    }
}
