using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// Logs where the host KEK comes from, once at start. The reference itself is never logged. The log states the custody the host is
/// actually using: <c>KekReference</c> is the bootstrap reference (setup writes it); the key file is under the boot root (doc 63), and
/// with no boot root it is the data-root key of the Development opt-out (doc 63 section 8), which is audited and not for real data.
/// </summary>
public sealed partial class KekHostOptionsLogger(IOptions<KekHostOptions> options, IConfiguration configuration, ILogger<KekHostOptionsLogger> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var referenceConfigured = options.Value.KekReference is not null;
        var bootRootConfigured = !string.IsNullOrWhiteSpace(configuration[KekComponent.BootRootKey]);
        LogKekOptionsLoaded(logger, referenceConfigured, bootRootConfigured);
        if (!bootRootConfigured)
        {
            LogDataRootKek(logger, KekComponent.BootRootKey);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Bazaar host KEK option loaded. KekReferenceConfigured={KekReferenceConfigured} BootRootConfigured={BootRootConfigured}")]
    private static partial void LogKekOptionsLoaded(ILogger logger, bool kekReferenceConfigured, bool bootRootConfigured);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No boot root is set, so the KEK is the data-root key of the Development opt-out (doc 63 section 8). It is not for real data; the opt-out is audited at every start. Set {BootRootKey} for an install.")]
    private static partial void LogDataRootKek(ILogger logger, string bootRootKey);
}
