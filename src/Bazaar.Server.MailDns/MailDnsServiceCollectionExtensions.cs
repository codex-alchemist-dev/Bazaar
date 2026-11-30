using Cdax.Setup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.MailDns;

/// <summary>DI registration for the mail DNS checker.</summary>
public static class MailDnsServiceCollectionExtensions
{
    /// <summary>
    /// Adds the checker, the DnsClient resolver and the setup step. The plan holds no domain, so unless the host registers an
    /// <see cref="IMailDnsRequestSource"/> the step reports that no domain is configured.
    /// </summary>
    public static IServiceCollection AddMailDns(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IDnsResolver, DnsClientResolver>();
        services.TryAddSingleton<IMailDnsChecker, MailDnsChecker>();
        services.TryAddSingleton<IMailDnsRequestSource, NoMailDnsRequestSource>();
        services.AddSingleton<ISetupStep, MailDnsSetupStep>();
        return services;
    }

    private sealed class NoMailDnsRequestSource : IMailDnsRequestSource
    {
        public Task<MailDnsRequest?> GetAsync(string backend, CancellationToken cancellationToken) => Task.FromResult<MailDnsRequest?>(null);
    }
}
