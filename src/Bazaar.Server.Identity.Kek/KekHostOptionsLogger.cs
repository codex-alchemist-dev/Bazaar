using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Identity.Kek;

/// <summary>Logs whether a KEK reference is configured, once at start. The reference itself is never logged.</summary>
public sealed partial class KekHostOptionsLogger(IOptions<KekHostOptions> options, ILogger<KekHostOptionsLogger> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        LogKekOptionsLoaded(logger, options.Value.KekReference is not null);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Bazaar host KEK option loaded. KekConfigured={KekConfigured}")]
    private static partial void LogKekOptionsLoaded(ILogger logger, bool kekConfigured);
}
