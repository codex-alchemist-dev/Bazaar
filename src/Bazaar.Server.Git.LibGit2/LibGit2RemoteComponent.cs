using Bazaar.Server.Modules.Health;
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
        DependsOn: [],
        SoftDependsOn: ["git"],
        Provides: ["provider:git-remote-libgit2"],
        Description: "LibGit2 transport for git fetch and push, used by the Vault and other git repositories.",
        Tags: ["git", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        // The host may ship without a credential source. The transport is then absent (null), and the Vault
        // provider reports "remote transport is not registered" when a fetch or push is attempted, instead of
        // failing the whole container.
        services.TryAddSingleton<IGitRemoteTransport>(sp =>
        {
            var credentials = sp.GetService<IGitCredentialSource>();
            return credentials is null ? null! : new LibGit2RemoteTransport(credentials, new LibGit2RemoteOptions());
        });
    }
}
