using Bazaar.Server.Agents.Settings;
using Cdax.Settings;

namespace Bazaar.Server.Agents.Turns;

/// <summary>Reads <c>runtime.turn_post_max_bytes</c> from the settings store, so an operator change applies to the next turn.</summary>
public sealed class SettingsTurnPostLimitSource(ISettingStore settings) : ITurnPostLimitSource
{
    private readonly ISettingStore _settings = settings ?? throw new ArgumentNullException(nameof(settings));

    /// <inheritdoc />
    public async ValueTask<int?> ReadMaxPostBytesAsync(CancellationToken ct)
    {
        return await _settings.GetAsync(AgentRuntimeSettings.TurnPostMaxBytesKey, cancellationToken: ct).ConfigureAwait(false);
    }
}
