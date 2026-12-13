using Bazaar.Server.Git;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// Test host settings and seeding for the sealed Vault (doc 61). The Vault is always sealed, so a test host puts its Vault inside the mount
/// root under its data root and makes the first commit through the host's own (sealed) git provider, as the setup step does.
/// </summary>
internal static class SealedVaultTestRig
{
    /// <summary>The Vault folder of a host with <paramref name="dataRoot"/>: inside the default mount root.</summary>
    public static string VaultPath(string dataRoot) => Path.Combine(dataRoot, "vault-mount", "vault");

    /// <summary>Adds the keys a test host needs for its mount: the test disk stands in for the encrypted volume (doc 63 development hosts).</summary>
    public static Dictionary<string, string?> WithMount(this Dictionary<string, string?> settings, string dataRoot)
    {
        settings["Bazaar:SealedVault:MountRootAttested"] = "true";
        settings["Bazaar:SealedGit:TempRoot"] = Path.Combine(dataRoot, "vault-mount", "tmp");
        return settings;
    }

    /// <summary>Creates the Vault repository through the host's git provider with one commit on <c>main</c>, so everything is sealed from the first write. A Vault that already has a commit is left alone.</summary>
    public static async Task SeedAsync(IServiceProvider services, string vaultPath, CancellationToken cancellationToken)
    {
        var git = services.GetRequiredService<IGitProvider>();
        await git.EnsureRepositoryAsync(vaultPath, cancellationToken);
        try
        {
            await git.ResolveCommitAsync(vaultPath, "HEAD", cancellationToken);
            return;
        }
        catch (ArgumentException)
        {
            // No commit yet: seed below.
        }

        await git.EnsureRepositoryAsync(vaultPath, cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(vaultPath, ".git", "HEAD"), "ref: refs/heads/main\n", cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(vaultPath, "Index.md"), "# Vault\n", cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(vaultPath, ".gitattributes"), "* text=auto eol=lf\n", cancellationToken);
        await git.CommitAsync(vaultPath, "initial", new GitIdentity("Writer", "writer@example.invalid"), cancellationToken);
    }
}
