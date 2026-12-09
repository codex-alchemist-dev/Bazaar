using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Resilience;

/// <summary>The one way a Bazaar module registers an outbound HTTP client (doc 05 "Outbound resilience").</summary>
public static class ResilientHttpClientExtensions
{
    /// <summary>The configuration section holding per-client overrides: <c>Bazaar:Resilience:&lt;client&gt;:*</c>.</summary>
    public const string SectionName = "Bazaar:Resilience";

    /// <summary>
    /// Registers a named <see cref="IHttpClientFactory"/> client with <paramref name="defaults"/> as its resilience profile. The
    /// Bazaar.Resilience module wraps the client's handler with the guards; without that module the client still carries the
    /// floor set here (a total timeout in Request mode). Operators override any value under <c>Bazaar:Resilience:&lt;name&gt;</c>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="name">The client name; also the settings segment, so lowercase letters, digits and dashes.</param>
    /// <param name="defaults">The shipped defaults for this client.</param>
    /// <param name="primaryHandler">An optional primary handler (proxy, certificate pinning, a fake in tests).</param>
    public static IHttpClientBuilder AddBazaarHttpClient(
        this IServiceCollection services,
        string name,
        HttpResilienceProfile? defaults = null,
        Func<IServiceProvider, HttpMessageHandler>? primaryHandler = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        // BindConfiguration needs an IConfiguration. A host always supplies one (its registration wins); a bare service collection
        // (a module's own test, a tool) gets an empty one, so registering a client never fails on a missing host service.
        services.TryAddSingleton<IConfiguration>(static _ => new ConfigurationBuilder().Build());

        var profile = defaults ?? new HttpResilienceProfile();
        services.AddOptions<HttpResilienceProfile>(name)
            .Configure(o => Copy(profile, o))
            .BindConfiguration($"{SectionName}:{name}");
        services.AddSingleton(new HttpResilienceClientDeclaration(name, profile.Mode));

        var builder = services.AddHttpClient(name);
        builder.ConfigureHttpClient((sp, client) =>
        {
            // The floor. Streaming has no total deadline; the module enforces headers and idle time.
            var p = HttpResilienceFloor.Clamp(sp.GetRequiredService<IOptionsMonitor<HttpResilienceProfile>>().Get(name));
            client.Timeout = p.Mode == HttpResilienceMode.Streaming ? Timeout.InfiniteTimeSpan : p.TotalTimeout;
        });
        // Pooled connections are recycled, so a client held for the life of the process still sees DNS changes.
        builder.ConfigurePrimaryHttpMessageHandler(sp =>
            primaryHandler?.Invoke(sp) ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) });

        return builder;
    }

    private static void Copy(HttpResilienceProfile from, HttpResilienceProfile to)
    {
        to.Mode = from.Mode;
        to.TotalTimeout = from.TotalTimeout;
        to.AttemptTimeout = from.AttemptTimeout;
        to.IdleTimeout = from.IdleTimeout;
        to.MaxRetries = from.MaxRetries;
        to.BaseDelay = from.BaseDelay;
        to.MaxDelay = from.MaxDelay;
        to.Jitter = from.Jitter;
        to.NonIdempotent = from.NonIdempotent;
        to.IdempotencyKeyHeader = from.IdempotencyKeyHeader;
        to.BreakerFailureRatio = from.BreakerFailureRatio;
        to.BreakerMinimumThroughput = from.BreakerMinimumThroughput;
        to.BreakerSamplingDuration = from.BreakerSamplingDuration;
        to.BreakerBreakDuration = from.BreakerBreakDuration;
        to.MaxConcurrency = from.MaxConcurrency;
        to.QueueTimeout = from.QueueTimeout;
    }
}

/// <summary>A client registered through <see cref="ResilientHttpClientExtensions.AddBazaarHttpClient"/>. The module reads these.</summary>
/// <param name="Name">The client name.</param>
/// <param name="Mode">Request or Streaming.</param>
public sealed record HttpResilienceClientDeclaration(string Name, HttpResilienceMode Mode);
