using Bazaar.Server.Agents.Settings;
using Cdax.Settings;

namespace Bazaar.Server.Agents.Turns;

/// <summary>
/// Reads <c>runtime.harness_profile</c> at the agent's scope (doc 06 "Harness profiles", item 2). A failed read answers
/// <see cref="HarnessProfile.Guided"/>, the default and the tighter profile.
/// </summary>
public sealed class SettingsHarnessProfileSource(ISettingStore settings) : IHarnessProfileSource
{
    private readonly ISettingStore _settings = settings ?? throw new ArgumentNullException(nameof(settings));

    /// <inheritdoc />
    public async ValueTask<HarnessProfile> GetAsync(Guid agentId, CancellationToken ct)
    {
        try
        {
            return await _settings.GetAsync(AgentRuntimeSettings.HarnessProfileKey, agentId.ToString("D"), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HarnessProfile.Guided;
        }
    }
}

/// <summary>Every agent runs guided: used when no settings store is registered.</summary>
internal sealed class FixedHarnessProfileSource : IHarnessProfileSource
{
    public ValueTask<HarnessProfile> GetAsync(Guid agentId, CancellationToken ct) => ValueTask.FromResult(HarnessProfile.Guided);
}
