using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.DataVolume;

/// <summary>
/// The development opt-out of the data volume requirement (doc 63 section 8). A host with no boot root starts only when
/// <c>DOTNET_ENVIRONMENT=Development</c> and <see cref="Key"/> is <c>true</c>. In any other environment the key is itself a
/// refusal, and an install that has a boot root is always guarded, so the opt-out never weakens a real install.
/// </summary>
public static class DataVolumeDevOptOut
{
    /// <summary>The explicit key a development host sets.</summary>
    public const string Key = "Bazaar:Host:DataVolume:DevOptOut";

    /// <summary>The audit kind written at every start that uses the opt-out.</summary>
    public const string AuditKind = "data_volume.dev_opt_out";

    /// <summary>True when the key is set to true, whatever the environment.</summary>
    public static bool IsRequested(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return bool.TryParse(configuration[Key], out var requested) && requested;
    }

    /// <summary>True when the opt-out is requested and the process runs with <c>DOTNET_ENVIRONMENT=Development</c>.</summary>
    public static bool IsAllowed(IConfiguration configuration) =>
        IsRequested(configuration)
        && string.Equals(Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase);

    /// <summary>The refusal for a host without a boot root that did not (or may not) use the opt-out.</summary>
    public static DataVolumeRefusedException Refusal(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var detail = IsRequested(configuration)
            ? $"{Key} is honoured only with DOTNET_ENVIRONMENT=Development."
            : "The encrypted data folder is a hard install requirement (doc 63). Run setup, or set the development opt-out in a Development environment.";
        return new DataVolumeRefusedException(DataVolumeRefusal.NotInitialised, $"{DataVolumeOptions.BootRootKey} is not set. {detail}");
    }
}

/// <summary>
/// Audits the development opt-out at every start (doc 63 section 8): one log warning and one audit entry. It is registered after the
/// schema step, so the audit log is ready; if the entry cannot be written the start fails, because an opt-out that is not audited is
/// not allowed.
/// </summary>
public sealed partial class DataVolumeDevOptOutAudit(IAuditLog audit, TimeProvider clock, ILogger<DataVolumeDevOptOutAudit> logger) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        LogOptOut(logger, DataVolumeDevOptOut.Key);
        await audit.AppendAsync(
            new AuditEntry(clock.GetUtcNow(), "host", DataVolumeDevOptOut.AuditKind, "{\"environment\":\"Development\",\"encrypted\":false}"),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Warning, Message = "The data folder is NOT encrypted: {Key} is set in a Development environment. Not for real data.")]
    private static partial void LogOptOut(ILogger logger, string key);
}
