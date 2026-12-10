using Bazaar.Server.VmImageBuild.Abstractions;
using Bazaar.Server.Vms.Environments;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.VmImageBuild;

/// <summary>
/// At host start, registers each sealed image in the image directory (<c>*.seal.json</c>) when the operator turned
/// <c>Bazaar:VmImageBuild:RegisterSealedImages</c> on. A missing directory, a missing database or a refused image is logged and never stops
/// the host; nothing is registered unless it verifies.
/// </summary>
public sealed partial class GoldenImageRegistrationService(VmImageBuildOptions options, IServiceProvider services, ILogger<GoldenImageRegistrationService> logger) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.RegisterSealedImages)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(options.ImageDirectory) || !Directory.Exists(options.ImageDirectory))
        {
            LogNoDirectory(logger);
            return;
        }

        if (services.GetService<IGoldenImageLookup>() is not { } lookup || services.GetService<IGoldenImageWriter>() is not { } writer)
        {
            LogNoRegistrar(logger);
            return;
        }

        var registrar = new GoldenImageRegistrar(services.GetServices<IGuestImageBuilder>(), lookup, writer, services.GetService<TimeProvider>() ?? TimeProvider.System);

        foreach (var seal in Directory.EnumerateFiles(options.ImageDirectory, "*.seal.json").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(seal);
            try
            {
                var result = await registrar.RegisterAsync(seal, cancellationToken).ConfigureAwait(false);
                LogResult(logger, name, result.Outcome, result.Message);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogFailed(logger, name, ex.GetType().Name);
            }
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Golden image registration is on but the image directory is not set or does not exist (Bazaar:VmImageBuild:ImageDirectory or Bazaar:Vms:Kvm:ImageDirectory).")]
    private static partial void LogNoDirectory(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Golden image registration is on but the VM database is not available, so no image was registered.")]
    private static partial void LogNoRegistrar(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Golden image {Seal}: {Outcome}. {Message}")]
    private static partial void LogResult(ILogger logger, string seal, GoldenImageRegistration outcome, string message);

    [LoggerMessage(Level = LogLevel.Error, Message = "Golden image {Seal} could not be registered ({ExceptionType}).")]
    private static partial void LogFailed(ILogger logger, string seal, string exceptionType);
}
