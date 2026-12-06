using System.Xml;
using Cdax.Settings;

namespace Bazaar.RyuseiFuda.Orrery;

/// <summary>
/// The caps the scheduler and the tools read (doc 38, Settings). Each pass or request asks for them again, so an operator's
/// change applies at the next pass with no restart.
/// </summary>
public interface IRyuseiLimitsSource
{
    Task<RyuseiLimits> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>Caps that never change. Used by tests and by hosts that have no settings store.</summary>
public sealed class FixedRyuseiLimitsSource(RyuseiLimits limits) : IRyuseiLimitsSource
{
    private readonly RyuseiLimits _limits = limits ?? throw new ArgumentNullException(nameof(limits));

    public Task<RyuseiLimits> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(_limits);
}

/// <summary>
/// Reads the <c>ryusei.*</c> caps from the settings store (<see cref="RyuseiSettings"/>). The wake cap is not a ryusei key:
/// it is the runtime's <c>runtime.guard.wakes_per_hour</c> (doc 06), passed in as <paramref name="maxAgentWakesPerHour"/>.
/// </summary>
public sealed class SettingStoreRyuseiLimitsSource(ISettingStore store, int maxAgentWakesPerHour) : IRyuseiLimitsSource
{
    private readonly ISettingStore _store = store ?? throw new ArgumentNullException(nameof(store));

    public async Task<RyuseiLimits> GetAsync(CancellationToken cancellationToken = default)
    {
        // The store validates every stored value on read, so each one already meets its floor here.
        var minInterval = await _store.GetAsync(RyuseiSettings.MinInterval, "", cancellationToken).ConfigureAwait(false);
        return new RyuseiLimits
        {
            MinInterval = XmlConvert.ToTimeSpan(minInterval),
            MaxTriggersPerAgent = await _store.GetAsync(RyuseiSettings.MaxTriggersPerAgent, "", cancellationToken).ConfigureAwait(false),
            MaxFiresPerDay = await _store.GetAsync(RyuseiSettings.MaxFiresPerDay, "", cancellationToken).ConfigureAwait(false),
            MaxChainDepth = await _store.GetAsync(RyuseiSettings.MaxChainDepth, "", cancellationToken).ConfigureAwait(false),
            CooldownSeconds = await _store.GetAsync(RyuseiSettings.CooldownSeconds, "", cancellationToken).ConfigureAwait(false),
            AutoPauseAfter = await _store.GetAsync(RyuseiSettings.AutoPauseAfter, "", cancellationToken).ConfigureAwait(false),
            MaxPingFanout = await _store.GetAsync(RyuseiSettings.MaxPingFanout, "", cancellationToken).ConfigureAwait(false),
            MaxAgentWakesPerHour = maxAgentWakesPerHour,
        };
    }
}
