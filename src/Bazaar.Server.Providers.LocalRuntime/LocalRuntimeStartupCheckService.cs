using Bazaar.Server.Secrets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Gateway.LocalRuntime;

/// <summary>
/// Runs <see cref="LocalRuntimeStartupCheck"/> when the host starts. Registered only by <see cref="LocalRuntimeComponent"/>, and
/// only when the source is enabled.
/// </summary>
public sealed class LocalRuntimeStartupCheckService(IOptions<LocalRuntimeOptions> options, ISecretResolver resolver, IProviderKeyReferences? keys = null) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) =>
        LocalRuntimeStartupCheck.VerifyKeyAsync(options.Value, resolver, cancellationToken, keys);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
