using Bazaar.Server.Modules.Health;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>Composition point for the built-in mail server, called by the host like the other mail providers.</summary>
public static class MailBuiltInServiceCollectionExtensions
{
    /// <summary>
    /// Registers the listener host, the status and the health contract, and fail-closed defaults for the seams other modules fill:
    /// <see cref="IMailboxAuthenticator"/> (denies every login until Identity provides one) and the two hand-over sinks (answer
    /// "try later" until the inbound pipeline and the outbound path register theirs). Registrations use TryAdd, so a later module
    /// replaces a default with <c>Replace</c>. Without <see cref="IMailboxStore"/>, <see cref="IBuiltInMailActivation"/> or a TLS
    /// certificate provider the module loads and stays idle or unhealthy; it never fails the host.
    /// </summary>
    public static IServiceCollection AddBazaarMailBuiltIn(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // Bound when a configuration is composed; without one the defaults apply (loopback only).
        services.AddOptions<BuiltInMailHostOptions>().Configure<IServiceProvider>((options, sp) =>
            sp.GetService<IConfiguration>()?.GetSection(BuiltInMailHostOptions.SectionName).Bind(options));
        services.TryAddSingleton<IMailboxAuthenticator, DenyAllMailboxAuthenticator>();
        services.TryAddSingleton<DeferringMailSink>();
        services.TryAddSingleton<IInboundMailSink>(sp => sp.GetRequiredService<DeferringMailSink>());
        services.TryAddSingleton<IMailSubmissionSink>(sp => sp.GetRequiredService<DeferringMailSink>());
        services.TryAddSingleton<BuiltInMailState>();
        services.AddSingleton<IModuleHealthContract>(sp =>
            new BuiltInMailHealth(sp.GetRequiredService<BuiltInMailState>(), sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddHostedService<BuiltInMailHostedService>();
        return services;
    }
}
