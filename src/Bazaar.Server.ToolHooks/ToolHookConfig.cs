using Cdax.Settings;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.ToolHooks;

/// <summary>What the chain reads for one call.</summary>
/// <param name="Mode">Install mode.</param>
/// <param name="CompanyRules">Install-scope rules.</param>
/// <param name="HookTimeout">Per-hook time limit.</param>
public sealed record ToolHookConfig(ToolHookMode Mode, IReadOnlyList<HookRule> CompanyRules, TimeSpan HookTimeout)
{
    /// <summary>Shipped defaults.</summary>
    public static ToolHookConfig Default { get; } = new(ToolHookMode.Normal, [], TimeSpan.FromMilliseconds(2000));

    /// <summary>What is used when settings were never readable: every non-read call asks.</summary>
    public static ToolHookConfig FailClosed { get; } = new(ToolHookMode.AskAll, [], TimeSpan.FromMilliseconds(2000));
}

/// <summary>Reads the install-wide hook configuration. Called once per call, so implementations must be cheap.</summary>
public interface IToolHookConfigSource
{
    /// <summary>The current configuration.</summary>
    ValueTask<ToolHookConfig> GetAsync(CancellationToken cancellationToken);
}

/// <summary>
/// A per-agent addition (the agent tier). It can only tighten: its mode counts only when stricter than the install mode, and
/// only its <c>deny</c> and <c>ask</c> rules are used. Set by the operator or owner, never by agent text.
/// </summary>
public interface IAgentToolHookSource
{
    /// <summary>The agent's settings, or null when it has none.</summary>
    ValueTask<AgentToolHookConfig?> GetAsync(string agentId, CancellationToken cancellationToken);
}

/// <summary>One agent's tighten-only addition.</summary>
/// <param name="Mode">Mode for this agent; ignored unless stricter than the install mode.</param>
/// <param name="Rules">Rules for this agent; allow rules are ignored.</param>
public sealed record AgentToolHookConfig(ToolHookMode? Mode, IReadOnlyList<HookRule> Rules);

/// <summary>Always the shipped defaults. Used when no settings store is registered.</summary>
public sealed class StaticToolHookConfigSource(ToolHookConfig config) : IToolHookConfigSource
{
    /// <inheritdoc />
    public ValueTask<ToolHookConfig> GetAsync(CancellationToken cancellationToken) => ValueTask.FromResult(config);
}

/// <summary>
/// Reads the three keys from the settings registry. A failed read keeps the last good value; if there never was one, the fail-closed
/// configuration applies (every non-read call asks), so a store outage never loosens anything.
/// </summary>
public sealed partial class SettingStoreToolHookConfigSource(ISettingStore store, ILogger<SettingStoreToolHookConfigSource>? logger = null) : IToolHookConfigSource
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Tool-hook settings could not be read ({ExceptionType}); using the last good value.")]
    private static partial void LogReadFailed(ILogger logger, string exceptionType);

    private volatile ToolHookConfig? _lastGood;
    private volatile bool _lastReadFailed;

    /// <summary>True when the most recent settings read failed (the last good value, or the fail-closed one, applied).</summary>
    public bool LastReadFailed => _lastReadFailed;

    /// <inheritdoc />
    public async ValueTask<ToolHookConfig> GetAsync(CancellationToken cancellationToken)
    {
        try
        {
            var mode = ToolHookSettings.ParseMode(await store.GetAsync(ToolHookSettings.Mode, cancellationToken: cancellationToken).ConfigureAwait(false))
                       ?? throw new FormatException("mode");
            var rules = HookRule.ParseList(await store.GetAsync(ToolHookSettings.Rules, cancellationToken: cancellationToken).ConfigureAwait(false));
            var timeout = await store.GetAsync(ToolHookSettings.HookTimeoutMs, cancellationToken: cancellationToken).ConfigureAwait(false);
            var config = new ToolHookConfig(mode, rules, TimeSpan.FromMilliseconds(Math.Clamp(timeout, ToolHookSettings.HookTimeoutMinMs, ToolHookSettings.HookTimeoutMaxMs)));
            _lastGood = config;
            _lastReadFailed = false;
            return config;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _lastReadFailed = true;
            if (logger is not null)
            {
                LogReadFailed(logger, ex.GetType().Name);
            }

            return _lastGood ?? ToolHookConfig.FailClosed;
        }
    }
}
