#if NET11_0_OR_GREATER
using Bazaar.Server.WebAdmin;
using Cdax.Status;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Degradation;

/// <summary>
/// One health check per declared need: healthy when every needed service is registered, degraded (never failing) when not.
/// Runtime reports from <see cref="IDegradedParts"/> that no declared need covers are added as degraded checks.
/// </summary>
public sealed class DegradationHealthSource(
    IEnumerable<DegradationNeed> needs,
    IServiceProviderIsService isService,
    IDegradedParts reported) : IAdminHealthSource
{
    /// <inheritdoc />
    public Task<IReadOnlyList<HealthCheck>> GetAsync(CancellationToken ct = default)
    {
        var checks = new List<HealthCheck>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var need in needs.OrderBy(n => n.Module, StringComparer.Ordinal).ThenBy(n => n.Part, StringComparer.Ordinal))
        {
            var missing = need.Needs.Where(t => !isService.IsService(t)).Select(t => t.Name).ToArray();
            var part = new DegradedPart(need.Module, need.Part, missing);
            seen.Add(part.Name);
            checks.Add(missing.Length == 0
                ? new HealthCheck(part.Name, HealthState.Healthy, null)
                : new HealthCheck(part.Name, HealthState.Degraded, part.Reason));
        }

        foreach (var part in reported.Snapshot().Where(p => !seen.Contains(p.Name)))
        {
            checks.Add(new HealthCheck(part.Name, HealthState.Degraded, part.Reason));
        }

        return Task.FromResult<IReadOnlyList<HealthCheck>>(checks);
    }
}
#endif
