using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Agents.Postgres;

/// <summary>
/// Gives each agent that has no grant row at all the operator's default tool grants (setting
/// <c>Bazaar:Agents:DefaultToolGrants</c>, doc 06, PROPOSED). Shipped default: the read-only tools <c>ryusei.list</c>,
/// <c>github.pr_read</c>, <c>memory_retrieve</c> and <c>kanban.list_mine</c>. Writes stay a Tier 2 approval (doc 07). An agent that already has any row, even a revoked one,
/// is left alone, so a revoke is never undone. Runs at start and then every minute, so a new agent gets its defaults soon after creation.
/// </summary>
public sealed partial class DefaultToolGrantService(
    PostgresAgentToolGrants grants,
    IConfiguration configuration,
    ILogger<DefaultToolGrantService> logger) : BackgroundService
{
    /// <summary>The configuration key holding the default tool names.</summary>
    public const string SettingKey = "Bazaar:Agents:DefaultToolGrants";

    /// <summary>The shipped default: read-only tools.</summary>
    public static readonly IReadOnlyList<string> ShippedDefault = ["ryusei.list", "github.pr_read", "memory_retrieve", "kanban.list_mine"];

    /// <summary>The changed-by label written with each default grant.</summary>
    public const string GrantedBy = "default-tool-grants";

    /// <summary>The tools to grant: the configured list when the key is present (an empty list switches defaults off), else the shipped default.</summary>
    public IReadOnlyList<string> ConfiguredTools()
    {
        var section = configuration.GetSection(SettingKey);
        if (!section.Exists())
            return ShippedDefault;
        return section.GetChildren().Select(c => c.Value).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            do
            {
                try
                {
                    var tools = ConfiguredTools();
                    if (tools.Count > 0)
                    {
                        var n = await grants.GrantDefaultsToUngrantedAsync(tools, GrantedBy, stoppingToken).ConfigureAwait(false);
                        if (n > 0)
                            LogGranted(n);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogFailed(ex);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Default tool grants written: {Count} grant rows for agents that had none.")]
    private partial void LogGranted(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Default tool grants failed; the next tick tries again.")]
    private partial void LogFailed(Exception ex);
}
