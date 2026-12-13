using Bazaar.Server.Git;
using Bazaar.Server.Vault.Git;
using Cdax.Setup;

namespace Bazaar.Server.Setup.Vault.Tests;

public sealed class DefaultVaultStepTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-defvault-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, true);
    }

    private static SetupApplyContext Context(string hash = "h1") =>
        new(hash, SetupEntryPath.Cli, "operator-test", null, null, SetupStateSnapshot.Empty, []);

    private DefaultVaultStep Step(Func<string, string?>? setting = null, IGitProvider? git = null) =>
        new(() => _root, setting ?? (_ => null), git ?? new LibGit2GitProvider());

    private string Repo => Path.Combine(_root, "vault-mount", "vault");

    [Fact]
    public async Task A_fresh_install_gets_a_repository_with_one_commit_and_a_host_file()
    {
        var ct = TestContext.Current.CancellationToken;

        var result = await Step().ApplyAsync(new SetupPlan(), Context(), ct);

        Assert.True(result.Succeeded, result.Message);
        var git = new LibGit2GitProvider();
        Assert.Matches("^[0-9a-f]{40}$", await git.ResolveCommitAsync(Repo, "HEAD", ct));
        Assert.Contains("Index.md", await git.ListFilesAsync(Repo, await git.HeadAsync(Repo, ct), ct));
    }

    [Fact]
    public async Task The_host_file_sets_every_key_the_memory_module_and_the_Constellation_read()
    {
        var ct = TestContext.Current.CancellationToken;
        await Step().ApplyAsync(new SetupPlan(), Context(), ct);

        string? Read(string key) => DefaultVaultHostConfig.ReadValue(_root, key);

        Assert.Equal(Repo, Read("Memory:Vault:RepoPath"));
        Assert.True(Guid.TryParse(Read("Memory:Vault:VaultId"), out var id));
        Assert.Equal(id.ToString(), Read("Constellation:VaultId"));
        Assert.Equal(DefaultVaultStep.WriterName, Read("Memory:Vault:WriterName"));
        Assert.Equal(DefaultVaultStep.WriterEmail, Read("Memory:Vault:WriterEmail"));
        Assert.Contains("{agent}", Read("Memory:Vault:AuthorEmailFormat"));
    }

    [Fact]
    public async Task A_second_apply_keeps_the_vault_id_and_makes_no_commit()
    {
        var ct = TestContext.Current.CancellationToken;
        var git = new LibGit2GitProvider();
        await Step().ApplyAsync(new SetupPlan(), Context(), ct);
        var id = DefaultVaultHostConfig.ReadValue(_root, DefaultVaultHostConfig.VaultIdKey);
        var head = await git.HeadAsync(Repo, ct);

        // After a restart the host reads the file, so the configured path is this step's own.
        var result = await Step(key => DefaultVaultHostConfig.ReadValue(_root, key)).ApplyAsync(new SetupPlan(), Context("h2"), ct);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(id, DefaultVaultHostConfig.ReadValue(_root, DefaultVaultHostConfig.VaultIdKey));
        Assert.Equal(head, await git.HeadAsync(Repo, ct));
    }

    [Fact]
    public async Task An_operator_repository_is_left_alone()
    {
        var ct = TestContext.Current.CancellationToken;

        var result = await Step(key => key == DefaultVaultHostConfig.RepoPathKey ? "/srv/their-vault" : null).ApplyAsync(new SetupPlan(), Context(), ct);

        Assert.True(result.Succeeded);
        Assert.False(File.Exists(DefaultVaultHostConfig.PathFor(_root)));
        Assert.False(Directory.Exists(Repo));
    }

    [Fact]
    public async Task Without_a_data_root_or_git_the_step_fails_with_a_message()
    {
        var ct = TestContext.Current.CancellationToken;

        Assert.False((await new DefaultVaultStep(() => string.Empty, _ => null, new LibGit2GitProvider()).ApplyAsync(new SetupPlan(), Context(), ct)).Succeeded);
        Assert.False((await new DefaultVaultStep(() => _root, _ => null, null).ApplyAsync(new SetupPlan(), Context(), ct)).Succeeded);
    }

    [Fact]
    public async Task Rollback_removes_the_file_this_run_wrote_and_keeps_the_repository()
    {
        var ct = TestContext.Current.CancellationToken;
        var step = Step();
        await step.ApplyAsync(new SetupPlan(), Context(), ct);

        await step.RollbackAsync(new SetupPlan(), Context(), ct);

        Assert.False(File.Exists(DefaultVaultHostConfig.PathFor(_root)));
        Assert.True(Directory.Exists(Repo));
    }
}
