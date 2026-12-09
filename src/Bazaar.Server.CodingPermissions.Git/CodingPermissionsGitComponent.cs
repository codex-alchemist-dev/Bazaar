using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CodingPermissions.Git;

/// <summary>
/// The git-push provider of the coding permissions (Provider). It binds the push gate, the owner-approval grants, the push session
/// records and the agent state to the running turns, the quarantine store and the kill switch. <see cref="CodingPermissionsGitServiceCollectionExtensions"/> adds them.
/// </summary>
public sealed class CodingPermissionsGitComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "coding-permissions-git",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["agent-turns", "approvals", "coding-permissions", "identity", "security"],
        Provides: ["coding-permissions:provider:git"],
        Description: "Push permission gate, owner approval filing and push session records for the coding harness.",
        Tags: ["coding", "permissions", "git", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
