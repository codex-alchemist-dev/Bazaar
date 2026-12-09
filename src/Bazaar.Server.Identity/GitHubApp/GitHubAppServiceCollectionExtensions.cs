using Bazaar.Server.Identity.Leases;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Identity.GitHubApp;

/// <summary>Registers the host-side GitHub App token minter and the host push token provider (doc 14; git pushes run host-side).</summary>
public static class GitHubAppServiceCollectionExtensions
{
    /// <summary>
    /// Registers the JWT signer, the installation-token client, <see cref="GitHubAppTokenMinter"/> and <see cref="HostPushTokenProvider"/>
    /// (TryAdd). The minter also needs <see cref="IGitHubAppKeyStore"/> and <see cref="IGitHubLeaseScope"/>; they are resolved lazily,
    /// so a host without them starts and fails closed when a token is requested. The API root comes from <see cref="GitHubEndpointSettings.ApiBaseAddressKey"/>.
    /// </summary>
    public static IServiceCollection AddBazaarGitHubAppTokens(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new GitHubAppJwtSigner(sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IGitHubInstallationTokenClient>(sp => new HttpGitHubInstallationTokenClient(
            new SocketsHttpHandler(),
            GitHubEndpointSettings.ParseApiBaseAddress(sp.GetService<IConfiguration>()?[GitHubEndpointSettings.ApiBaseAddressKey])));
        services.TryAddSingleton(sp => new GitHubAppTokenMinter(
            sp.GetRequiredService<IGitHubAppKeyStore>(),
            sp.GetRequiredService<GitHubAppJwtSigner>(),
            sp.GetRequiredService<IGitHubInstallationTokenClient>(),
            sp.GetRequiredService<IGitHubLeaseScope>(),
            sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(sp => new HostPushTokenProvider(sp.GetRequiredService<GitHubAppTokenMinter>()));
        services.TryAddSingleton<IGitHubLeaseScope>(sp => new LeaseGitHubRepositoryScope(
            sp.GetRequiredService<ICredentialLeaseStore>(),
            sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IGitHubAppTokenPort>(sp => new GitHubAppTokenPort(sp.GetRequiredService<GitHubAppTokenMinter>()));
        return services;
    }
}
