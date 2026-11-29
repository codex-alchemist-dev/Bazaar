using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Git.LibGit2;

/// <summary>
/// Registers the LibGit2 fetch and push transport (<see cref="IGitRemoteTransport"/>). The host supplies
/// <see cref="IGitCredentialSource"/>; the Vault git provider resolves the transport and delegates to it.
/// </summary>
public sealed class LibGit2RemoteComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "git.libgit2.remote",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["git"],
        Provides: ["provider:git-remote-libgit2"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton<IGitRemoteTransport>(sp => new LibGit2RemoteTransport(
            sp.GetRequiredService<IGitCredentialSource>(),
            new LibGit2RemoteOptions()));
    }
}
