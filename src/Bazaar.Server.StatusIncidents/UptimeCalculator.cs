using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// The rolling uptime figure from the module's own samples (doc 77 section 8.3), not from Kodo's journal. Outage minutes count as
/// down and so do minutes with no sample (the module itself was not running); degraded counts as up. Maintenance minutes leave
/// the denominator. The window starts at the first sample, so a new install does not begin at zero. No samples gives null.
/// </summary>
public static class UptimeCalculator
{
    public static IReadOnlyList<PublicUptime> Compute(
        IReadOnlyList<StatusComponent> components, IReadOnlyList<ComponentSample> samples, DateTimeOffset now, int windowDays)
    {
        var windowStart = now - TimeSpan.FromDays(windowDays);
        var result = new List<PublicUptime>();
        foreach (var component in components)
        {
            var mine = samples.Where(s => s.ComponentId == component.Id && s.Bucket >= windowStart && s.Bucket <= now).ToList();
            if (mine.Count == 0)
            {
                result.Add(new PublicUptime(component.Id, null));
                continue;
            }

            var first = mine.Min(s => s.Bucket);
            var totalMinutes = (long)Math.Floor((now - first).TotalMinutes) + 1;
            var maintenance = mine.Count(s => s.State == ComponentState.Maintenance);
            var up = mine.Count(s => s.State is ComponentState.Operational or ComponentState.Degraded);
            var denominator = Math.Max(1, totalMinutes - maintenance);
            var permyriad = (int)Math.Clamp(up * 10000L / denominator, 0, 10000);
            result.Add(new PublicUptime(component.Id, permyriad));
        }

        return result;
    }
}
