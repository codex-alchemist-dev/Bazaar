using Bazaar.Approvals;
using Bazaar.Server.CodingGit;
using Bazaar.Server.CodingGit.Fakes;
using Bazaar.Server.CodingGit.GitHub;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.CodingWorkspace;
using Bazaar.Server.CodingWorkspace.Fakes;
using Bazaar.Server.Git;
using Bazaar.Server.Git.Forge;
using Bazaar.Server.Git.GitHub;
using Bazaar.Server.Git.LibGit2;
using Bazaar.Server.Git.Merge;
using Bazaar.Server.GitHub.Workspace;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Vault.Git;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// The agent's push path composed the way the host composes it (doc 17 "Git workflow", doc 21 "Git operations", doc 52): the task worktree flow,
/// <see cref="CodingGitService"/> with its push gate, <see cref="GitWorkspaceHostPushPort"/> over <see cref="GitWorkspace"/> and the LibGit2 remote
/// transport (a real https push with a leased installation token), the GitHub forge provider (draft PR) and the owner-signed merge gate with the
/// GitHub merge executor. The forge is <see cref="StubGitHubServer"/> with a git remote behind it. Only two things are stand-ins: the credential
/// source (a fixed token, because no GitHub App exists) and the owner signature check (accepts the approval; the signature scheme has its own tests).
/// The push host allow-list is set in code, as doc 21 says a test harness does.
/// </summary>
public sealed class PushFlow
{
    public const string RepoId = TaskWorkspaceFlow.RepoId;
    public const string Owner = "acme";
    public const string Repo = "sample";
    public const string Token = "ghs_e2e_installation_token_0123456789";

    private PushFlow(TaskWorkspaceFlow flow, IForgeRegistry forges, OwnerSignedMergeGate gate, RecordingCredentials credentials, RecordingAudit audit, FakePushGate pushGate)
    {
        Flow = flow;
        Forges = forges;
        MergeGate = gate;
        Credentials = credentials;
        Audit = audit;
        PushGate = pushGate;
    }

    public TaskWorkspaceFlow Flow { get; }

    public IForgeRegistry Forges { get; }

    public OwnerSignedMergeGate MergeGate { get; }

    public RecordingCredentials Credentials { get; }

    public RecordingAudit Audit { get; }

    public FakePushGate PushGate { get; }

    public static PushFlow Create(string clonePath, string root, StubGitHubServer github)
    {
        var credentials = new RecordingCredentials(Token);
        var forge = new GitHubForgeProvider(new HttpClient(github.CreateTrustingHandler()), credentials, new GitHubOptions { BaseUrl = github.BaseAddress });
        var executor = new GitHubMergeExecutor(new HttpClient(github.CreateTrustingHandler()), credentials, new GitHubOptions { BaseUrl = github.BaseAddress });
        var forges = new ForgeRegistry([forge], [executor]);

        var directory = new SingleRepoDirectory(new GitRepositoryInfo(RepoId, new Bazaar.Server.Git.RepoRef("github", $"{Owner}/{Repo}"), clonePath, "11", null));
        var git = new LibGit2GitProvider(directory, new LibGit2RemoteTransport(credentials, new LibGit2RemoteOptions()));
        var workspaceOptions = new CodingWorkspaceOptions { Root = root };
        var layout = new WorkShareLayout(new ConfiguredAgentWorkShareSource(workspaceOptions));
        var repos = new InMemoryCodingRepoSource();
        repos.Set(new CodingRepoRecord(new Bazaar.Server.CodingGit.RepoRef(RepoId, "main"), clonePath, 11, Owner, Repo, 99));
        var codingRepos = new CodingRepoDirectoryAdapter(repos);

        var workspace = new GitWorkspace(
            git,
            new GitWorkspaceOptions { RootPath = root, GitHubHosts = ["127.0.0.1"] },
            new WorkShareLayoutRootResolver(layout));
        var engine = new GitWorkspaceCodingGitEngine(workspace, root, codingRepos, layout);
        var port = new GitWorkspaceHostPushPort(workspace, root, forges, codingRepos, $"https://127.0.0.1:{github.Port}", layout);
        var pushGate = new FakePushGate();
        var service = new CodingGitService(layout, engine, port, pushGate, new FakeAgentGitIdentity(), new WorktreeLocks());
        var registry = new CodingWorktreeRegistry();
        var flow = new TaskWorkspaceFlow(
            new CodingTaskWorkspace(service, repos, layout, new CodingWorktreeRegistryRegistrar(registry), RepoId), service, registry, root);

        var audit = new RecordingAudit();
        return new PushFlow(flow, forges, new OwnerSignedMergeGate(forges, new AcceptingOwnerVerifier(), audit), credentials, audit, pushGate);
    }

    /// <summary>A merge approval for <paramref name="pr"/> at <paramref name="head"/>, as the owner's device would produce it.</summary>
    public static OwnerMergeApproval Approval(PrRef pr, MergeRequest merge) => new(
        pr,
        new OwnerPayload(
            GitMergeArgs.Action, Guid.NewGuid(), GitMergeArgs.Hash(pr, merge), merge.HeadSha, Guid.NewGuid(), "owner-device",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5), System.Security.Cryptography.RandomNumberGenerator.GetBytes(OwnerSignedPayload.NonceLength)),
        [1, 2, 3]);
}

/// <summary>The credential source stand-in: one fixed token for every lease, recording which operation asked.</summary>
public sealed class RecordingCredentials(string token) : IGitCredentialSource
{
    private readonly List<(string Repo, GitOperation Operation)> _leases = [];

    public IReadOnlyList<(string Repo, GitOperation Operation)> Leases
    {
        get
        {
            lock (_leases)
            {
                return [.. _leases];
            }
        }
    }

    public Task<GitCredential> LeaseAsync(Bazaar.Server.Git.RepoRef repo, GitOperation operation, CancellationToken cancellationToken)
    {
        lock (_leases)
        {
            _leases.Add((repo.FullName, operation));
        }

        return Task.FromResult(new GitCredential("x-access-token", token, DateTimeOffset.UtcNow.AddMinutes(30)));
    }
}

internal sealed class SingleRepoDirectory(GitRepositoryInfo info) : IGitRepositoryDirectory
{
    public Task<GitRepositoryInfo?> FindAsync(string repositoryId, CancellationToken cancellationToken) =>
        Task.FromResult<GitRepositoryInfo?>(repositoryId == info.RepositoryId ? info : null);

    public Task<IReadOnlyList<GitRepositoryInfo>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<GitRepositoryInfo>>([info]);
}

/// <summary>Accepts every approval and refuses a nonce used twice, like the real verifier's one-time rule.</summary>
internal sealed class AcceptingOwnerVerifier : IOwnerSignatureChecker
{
    private readonly HashSet<string> _spent = [];

    public Task<OwnerSignatureVerdict> CheckAsync(OwnerPayload payload, byte[] signature, DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult(OwnerSignatureVerdict.Valid);

    public async Task<OwnerSignatureVerdict> VerifyAsync(OwnerPayload payload, byte[] signature, DateTimeOffset now, CancellationToken cancellationToken) =>
        await TrySpendAsync(payload, cancellationToken) ? OwnerSignatureVerdict.Valid : OwnerSignatureVerdict.NonceReplayed;

    public Task<bool> TrySpendAsync(OwnerPayload payload, CancellationToken cancellationToken)
    {
        lock (_spent)
        {
            return Task.FromResult(_spent.Add(Convert.ToHexStringLower(payload.Nonce)));
        }
    }
}

public sealed class RecordingAudit : IAuditLog
{
    private readonly List<AuditEntry> _entries = [];

    public IReadOnlyList<AuditEntry> Entries
    {
        get
        {
            lock (_entries)
            {
                return [.. _entries];
            }
        }
    }

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        lock (_entries)
        {
            _entries.Add(e);
        }

        return Task.CompletedTask;
    }
}
