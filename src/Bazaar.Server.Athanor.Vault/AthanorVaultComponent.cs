using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Athanor.Vault;

/// <summary>The athanor-vault component (Feature). It registers no services yet; the feature's services are added here as they land.</summary>
public sealed class AthanorVaultComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "athanor-vault",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        // Without vault or git the Vault workspace answers unavailable (editor.unavailable); without athanor there is no editor to adapt and it stays idle.
        SoftDependsOn: ["athanor", "vault", "git"],
        Provides: ["feature:athanor-vault"],
        EnabledByDefault: false,
        Description: "Vault-backed storage for the Athanor editor. Registers the vault workspace of the editor when a vault checkout is configured.",
        Tags: ["vault", "coding"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // When Memory:Vault:RepoPath is set, the "vault" workspace is that checkout and its saves go through the Vault writer (doc 57
        // section 6, doc 18 write path). Commits are authored as Memory:Vault:WriterName and WriterEmail; edit worktrees live in
        // Bazaar:Athanor:VaultWorktreeRoot (default: a sibling folder <RepoPath>.athanor-worktrees). Unset, nothing is registered.
        var repoPath = configuration["Memory:Vault:RepoPath"];
        if (string.IsNullOrWhiteSpace(repoPath))
        {
            return;
        }

        var name = configuration["Memory:Vault:WriterName"];
        var email = configuration["Memory:Vault:WriterEmail"];
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(email))
        {
            throw new InvalidOperationException("Memory:Vault:WriterName and Memory:Vault:WriterEmail are required when Memory:Vault:RepoPath is set.");
        }

        var worktreeRoot = configuration["Bazaar:Athanor:VaultWorktreeRoot"] is { Length: > 0 } configured
            ? configured
            : repoPath.TrimEnd('/', '\\') + ".athanor-worktrees";
        services.AddBazaarAthanorVault(new VaultEditorOptions(VaultEditorOptions.DefaultWorkspaceId, repoPath, worktreeRoot, new Bazaar.Server.Git.GitIdentity(name, email)));
    }
}
