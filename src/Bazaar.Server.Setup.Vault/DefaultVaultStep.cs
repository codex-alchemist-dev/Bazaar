using Bazaar.Server.Git;
using Cdax.Setup;

namespace Bazaar.Server.Setup.Vault;

/// <summary>
/// Setup step <c>vault.default</c> (doc 45 step 13a, PROPOSED): gives a fresh install its default Vault, so agent memory and the
/// Constellation graph have somewhere to live without the operator choosing keys first. It makes the git repository
/// <c>&lt;dataRoot&gt;/vault-mount/vault</c> with one first commit, picks a Vault id once, and writes <see cref="DefaultVaultHostConfig"/> for the
/// host to read at its next start. It does nothing when the operator already set <c>Memory:Vault:RepoPath</c> to a repository of their own.
/// The Vault is always sealed (doc 61): the repository sits inside the sealed Vault's mount root, and the git provider the step receives
/// is the sealed one, so no plaintext copy is ever left on disk. It runs before the Constitution seed, which finds the keys through the same file. A second apply keeps the id and makes no commit.
/// </summary>
public sealed class DefaultVaultStep(Func<string> dataRoot, Func<string, string?> setting, IGitProvider? git) : ISetupStep
{
    /// <summary>The step id.</summary>
    public const string StepId = "vault.default";

    /// <summary>After the owner (60), before the Constitution seed (134).</summary>
    public const int StepOrder = 100;

    /// <summary>The committer name. A role label, not a person.</summary>
    public const string WriterName = "Bazaar";

    /// <summary>The committer email: a reserved <c>.invalid</c> address, so no real domain is claimed. The operator overrides it with the <c>Memory:Vault:*</c> keys.</summary>
    public const string WriterEmail = "bazaar@bazaar.invalid";

    /// <summary>The agent author email format.</summary>
    public const string AuthorEmailFormat = "{agent}@bazaar.invalid";

    /// <summary>The sealed Vault's mount root under the data root (doc 61, <c>SealedVaultComponent.DefaultMountFolder</c>).</summary>
    public const string MountFolder = "vault-mount";

    /// <summary>The Vault folder inside the mount root.</summary>
    public const string RepoFolder = "vault";

    private const string _firstCommit = "Create the default Vault\n\nBazaar-Setup: vault.default\n";

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]?> _previousByPlanHash = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Id => StepId;

    /// <inheritdoc />
    public int Order => StepOrder;

    /// <inheritdoc />
    public async Task<SetupStepResult> ApplyAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);
        var root = dataRoot();
        if (string.IsNullOrWhiteSpace(root))
        {
            return new SetupStepResult(false, "Bazaar:Host:DataRoot is not set, so the default Vault has nowhere to live.");
        }

        var repo = Path.Combine(root, MountFolder, RepoFolder);
        var configured = setting(DefaultVaultHostConfig.RepoPathKey);
        var ours = DefaultVaultHostConfig.ReadValue(root, DefaultVaultHostConfig.RepoPathKey);
        if (!string.IsNullOrWhiteSpace(configured) && !string.Equals(configured, ours, StringComparison.Ordinal))
        {
            return new SetupStepResult(true, "Memory:Vault:RepoPath is set by the operator; no default Vault is made.");
        }

        if (git is null)
        {
            return new SetupStepResult(false, "The git module is not installed, so the default Vault cannot be created. Set Memory:Vault:RepoPath to an existing repository instead.");
        }

        var vaultId = Guid.TryParse(DefaultVaultHostConfig.ReadValue(root, DefaultVaultHostConfig.VaultIdKey), out var existing) ? existing : Guid.CreateVersion7();
        try
        {
            await git.EnsureRepositoryAsync(repo, cancellationToken).ConfigureAwait(false);
            if (!await HasCommitAsync(repo, cancellationToken).ConfigureAwait(false))
            {
                var index = Path.Combine(repo, "Index.md");
                if (!File.Exists(index))
                {
                    await File.WriteAllTextAsync(index, "# Vault\n\nThe default Vault of this install. Agent memory is under `agents/`.\n", cancellationToken).ConfigureAwait(false);
                }

                await git.CommitAsync(repo, _firstCommit, new GitIdentity(WriterName, WriterEmail), cancellationToken).ConfigureAwait(false);
            }

            var body = DefaultVaultHostConfig.Render(repo, vaultId, WriterName, WriterEmail, AuthorEmailFormat);
            _previousByPlanHash.TryAdd(context.PlanHash, DefaultVaultHostConfig.Write(root, body));
            return new SetupStepResult(true, "The default Vault is ready; the host reads it from config/vault.json at its next start.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitOperationException)
        {
            return new SetupStepResult(false, "The default Vault could not be created in the data root.");
        }
    }

    /// <inheritdoc />
    public Task RollbackAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);
        // The repository stays (history is append-only); only the host file goes back.
        if (_previousByPlanHash.TryRemove(context.PlanHash, out var previous))
        {
            DefaultVaultHostConfig.Restore(dataRoot(), previous);
        }

        return Task.CompletedTask;
    }

    private async Task<bool> HasCommitAsync(string repo, CancellationToken cancellationToken)
    {
        try
        {
            await git!.ResolveCommitAsync(repo, "HEAD", cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
