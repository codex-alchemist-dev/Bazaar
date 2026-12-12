namespace Bazaar.Server.Agents.Onboarding;

/// <summary>What a newly hired agent is shown about the company: the active objectives and a short board summary.</summary>
public interface IOnboardingBrief
{
    /// <summary>Up to <paramref name="max"/> lines naming active objectives (path and title). Empty when none or unreadable.</summary>
    Task<IReadOnlyList<string>> ObjectiveLinesAsync(int max, CancellationToken ct);

    /// <summary>One line per column with a count, then the first cards of Ready and In progress, at most <paramref name="perColumn"/> each.</summary>
    Task<IReadOnlyList<string>> BoardLinesAsync(int perColumn, CancellationToken ct);
}
