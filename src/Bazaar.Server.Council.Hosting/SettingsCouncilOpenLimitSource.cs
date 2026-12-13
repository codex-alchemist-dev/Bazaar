using Bazaar.Server.Council.Service;
using Bazaar.Server.Council.Settings;
using Cdax.Settings;

namespace Bazaar.Server.Council.Hosting;

/// <summary>
/// <see cref="ICouncilOpenLimitSource"/> over the <c>council.open_votes_per_agent_day</c> setting (doc 10, Abuse). It reads the store on every
/// call, so an operator change applies to the next vote an agent tries to open.
/// </summary>
public sealed class SettingsCouncilOpenLimitSource(ISettingStore settings) : ICouncilOpenLimitSource
{
    /// <inheritdoc />
    public Task<int> GetOpenVotesPerAgentDayAsync(CancellationToken ct) =>
        settings.GetAsync(CouncilSettings.OpenVotesPerAgentDay, cancellationToken: ct);
}
