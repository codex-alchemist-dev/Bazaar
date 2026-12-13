using Bazaar.EndToEnd.Tests.Harness;
using Bazaar.Secrets;
using Bazaar.Server.Git;
using Bazaar.Server.Git.Forge;
using Bazaar.Server.Git.GitLab;
using Bazaar.Server.Git.LibGit2;
using Bazaar.Server.Git.Merge;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.GitLab;
using Bazaar.Server.Identity.Leases;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// The GitLab leg of the forge path (docs/design/21 "GitLab credentials" [PROPOSED], docs/design/14 "GitLab access tokens", docs/design/52).
/// The credential seam is composed as the host composes it: the Identity Service holds a GitLab access token per agent in the secret store and serves
/// it only for a project in the agent's lease, <see cref="GitLabRepoCredentialSource"/> asks for it, and <see cref="ForgeRoutingGitCredentialSource"/>
/// sends GitLab repositories to it. A real <c>git push</c> over https lands in a real bare repository behind <see cref="StubGitLabServer"/>, the draft
/// merge request opens through the GitLab forge provider, and the owner-signed squash merge runs through the GitLab merge executor with the owner-class
/// merge token. No GitLab account, token or network is involved.
/// </summary>
public sealed class GitLabPushAndMrTests
{
    private const string _project = "group/sub/project";
    private const string _branch = "agent/fix-add";
    private const string _agent = "agent-1";
    private const string _agentToken = "glpat-agent-1-0123456789";
    private const string _ownerToken = "glpat-owner-merge-9876543210";

    private static class NativeEnvironment
    {
#pragma warning disable SYSLIB1054, CA2101 // LibraryImport needs unsafe code, which this test project does not allow; the strings are marshalled as UTF-8 explicitly.
        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "setenv")]
        private static extern int SetEnv([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string name, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string value, int overwrite);
#pragma warning restore SYSLIB1054, CA2101

        public static void Set(string name, string value) => Assert.Equal(0, SetEnv(name, value, 1));
    }

    private sealed class MemorySecretStore : ISecretStore
    {
        private readonly Dictionary<string, byte[]> _values = [];

        public Task PutAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretValue value, CancellationToken ct)
        {
            _values[name.Value] = value.Bytes.ToArray();
            return Task.CompletedTask;
        }

        public Task<SecretValue> GetAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretPurpose purpose, CancellationToken ct) =>
            _values.TryGetValue(name.Value, out var bytes) ? Task.FromResult(new SecretValue(bytes)) : throw new SecretNotFoundException("none");

        public Task DeleteAsync(SecretCaller caller, SecretScope scope, SecretName name, CancellationToken ct) => throw new NotSupportedException();

        public Task CryptoEraseAsync(SecretCaller caller, AgentId agent, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FallbackSource : IGitCredentialSource
    {
        public Task<GitCredential> LeaseAsync(RepoRef repo, GitOperation operation, CancellationToken cancellationToken) =>
            throw new GitCredentialUnavailableException(repo, operation);
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly SampleRepo _repo;
        private readonly string _root;

        private Rig(SampleRepo repo, string root, StubGitLabServer gitlab, ServiceProvider services, IForgeRegistry forges, LibGit2RemoteTransport transport, InMemoryCredentialLeaseStore leases)
        {
            _repo = repo;
            _root = root;
            Gitlab = gitlab;
            Services = services;
            Forges = forges;
            Transport = transport;
            Leases = leases;
        }

        public StubGitLabServer Gitlab { get; }

        public ServiceProvider Services { get; }

        public IForgeRegistry Forges { get; }

        public LibGit2RemoteTransport Transport { get; }

        public InMemoryCredentialLeaseStore Leases { get; }

        public string Clone => _repo.MainPath;

        public string Bare => Gitlab.BareRepoPath(_project);

        public static async Task<Rig?> CreateAsync(CancellationToken ct)
        {
            // The native TLS trust hook is the OpenSSL variable; Windows uses its own certificate store, so the test is Linux-only.
            if (!OperatingSystem.IsLinux())
            {
                return null;
            }

            var repo = await SampleRepo.TryCreateAsync(ct);
            if (repo is null)
            {
                return null;
            }

            var root = Path.Combine(Path.GetTempPath(), "bazaar-e2e-gitlab-" + Guid.NewGuid().ToString("N"));
            var gitRoot = Path.Combine(root, "forge");
            var bare = Path.Combine(gitRoot, "group", "sub", "project.git");
            Directory.CreateDirectory(Path.GetDirectoryName(bare)!);
            await SampleRepo.GitAsync(root, ["clone", "-q", "--bare", repo.MainPath, bare], ct);
            await SampleRepo.GitAsync(bare, ["config", "http.receivepack", "true"], ct);

            var gitlab = await StubGitLabServer.StartAsync(gitRoot, _agentToken, _ownerToken);
            NativeEnvironment.Set("SSL_CERT_FILE", StubGitHubServer.CertificatePemPath);
            await SampleRepo.GitAsync(repo.MainPath, ["remote", "add", "origin", $"https://127.0.0.1:{gitlab.Port}/{_project}.git"], ct);
            // The transport finds the forge from the repository marker, as the host's repository directory writes it.
            await File.WriteAllLinesAsync(Path.Combine(repo.MainPath, ".git", "bazaar-repo"), ["gitlab", _project], ct);

            // Identity: the operator stored one token per agent and one owner-class merge token; the agent's lease names the one project.
            var time = TimeProvider.System;
            var secrets = new MemorySecretStore();
            var keys = new SecretStoreGitLabKeyStore(secrets, time);
            await keys.SetTokenAsync(_agent, new GitLabCredentials(_agentToken, null), ct);
            await keys.SetTokenAsync("agent-2", new GitLabCredentials("glpat-agent-2-never-served", null), ct);
            await keys.SetTokenAsync(OwnerMergeCredential.AgentId, new GitLabCredentials(_ownerToken, null), ct);
            var leases = new InMemoryCredentialLeaseStore(time);
            await leases.IssueAsync(new LeaseId(Guid.NewGuid()), _agent, new CredentialId(Guid.NewGuid()), LeaseGitLabProjectScope.ProjectScopePrefix + _project, DateTimeOffset.UtcNow.AddHours(1), null, ct);

            var services = new ServiceCollection();
            services.AddSingleton<IGitCredentialSource>(new FallbackSource());
            services.AddSingleton<IGitLabKeyStore>(keys);
            services.AddSingleton(new LeaseGitLabProjectScope(leases, time));
            services.AddSingleton<IGitLabTokenPort>(sp => new GitLabTokenPort(keys, sp.GetRequiredService<LeaseGitLabProjectScope>(), time));
            services.AddBazaarGitLabCredentialSource();
            var provider = services.BuildServiceProvider();
            var credentials = provider.GetRequiredService<IGitCredentialSource>();

            var options = new GitLabOptions { BaseUrl = gitlab.BaseAddress };
            var forge = new GitLabForgeProvider(new HttpClient(StubGitLabServer.CreateTrustingHandler()), credentials, options);
            var executor = new GitLabMergeExecutor(new HttpClient(StubGitLabServer.CreateTrustingHandler()), credentials, options);
            var transport = new LibGit2RemoteTransport(credentials, new LibGit2RemoteOptions());
            return new Rig(repo, root, gitlab, provider, new ForgeRegistry([forge], [executor]), transport, leases);
        }

        public async ValueTask DisposeAsync()
        {
            await Gitlab.DisposeAsync();
            await Services.DisposeAsync();
            _repo.Dispose();
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        /// <summary>One fix commit on the agent branch in the local clone. Returns its sha.</summary>
        public async Task<string> CommitFixAsync(CancellationToken ct)
        {
            await SampleRepo.GitAsync(Clone, ["checkout", "-q", "-b", _branch], ct);
            await SampleRepo.ApplyAsync(Clone, SampleRepo.FixDiff, ct);
            await SampleRepo.GitAsync(Clone, ["-c", "user.name=Agent One", "-c", "user.email=agent-1@bazaar.invalid", "commit", "-q", "-am", "fix(add): add instead of subtract"], ct);
            return (await SampleRepo.GitAsync(Clone, ["rev-parse", "HEAD"], ct)).Trim();
        }
    }

    [Fact]
    public async Task The_agent_pushes_over_https_with_its_own_gitlab_token_and_opens_a_draft_merge_request()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(ct);
        Assert.SkipWhen(rig is null, "Needs Linux with git and sh (libgit2 trusts the stub certificate through OpenSSL).");
        var local = await rig.CommitFixAsync(ct);

        PrSummary mr;
        using (GitLabAgentScope.Use(_agent))
        {
            await rig.Transport.PushAsync(rig.Clone, _branch, ct);
            mr = await rig.Forges.Resolve("gitlab").OpenDraftPrAsync(
                new OpenPrRequest(new RepoRef("gitlab", _project), new BranchName(_branch), new BranchName("main"), "fix(add): add instead of subtract", "Fixes the failing test."), ct);
        }

        // The branch is in the forge's repository at the agent's commit; main did not move.
        Assert.Equal(local, (await SampleRepo.GitAsync(rig.Bare, ["rev-parse", "refs/heads/" + _branch], ct)).Trim());
        // The first git request is anonymous (the forge challenges with 401); every request after it carries the agent's token as the Basic password.
        var authorizations = rig.Gitlab.GitAuthorizations;
        Assert.Equal("", authorizations.First());
        Assert.True(authorizations.Count >= 2);
        Assert.All(authorizations.Skip(1), a => Assert.Equal("oauth2:" + _agentToken, System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(a["Basic ".Length..]))));
        // The merge request: a draft on the agent branch, created with the agent's token in PRIVATE-TOKEN, on the nested project path.
        Assert.True(mr.Draft);
        Assert.Equal(new PrRef("gitlab", _project, mr.Pr.Number), mr.Pr);
        var create = Assert.Single(rig.Gitlab.Requests, r => r.Method == "POST");
        Assert.Equal(_project, create.Project);
        Assert.Equal(_agentToken, create.Token);
        Assert.Contains("\"source_branch\":\"" + _branch + "\"", create.Body, StringComparison.Ordinal);
        Assert.Contains("Draft:", create.Body, StringComparison.Ordinal);
        Assert.All(rig.Gitlab.Requests, r => Assert.Equal(_agentToken, r.Token));
    }

    [Fact]
    public async Task The_owner_signed_merge_uses_the_owner_merge_token_and_squashes_into_main_and_a_replay_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(ct);
        Assert.SkipWhen(rig is null, "Needs Linux with git and sh (libgit2 trusts the stub certificate through OpenSSL).");
        await rig.CommitFixAsync(ct);
        PrSummary opened;
        using (GitLabAgentScope.Use(_agent))
        {
            await rig.Transport.PushAsync(rig.Clone, _branch, ct);
            opened = await rig.Forges.Resolve("gitlab").OpenDraftPrAsync(
                new OpenPrRequest(new RepoRef("gitlab", _project), new BranchName(_branch), new BranchName("main"), "fix(add): add instead of subtract", "Fixes the failing test."), ct);
        }

        var pr = opened.Pr;
        string head;
        using (GitLabAgentScope.Use(_agent))
        {
            head = await rig.Forges.Resolve("gitlab").GetHeadShaAsync(pr, ct);
        }

        Assert.Equal((await SampleRepo.GitAsync(rig.Bare, ["rev-parse", "refs/heads/" + _branch], ct)).Trim(), head);
        var audit = new RecordingAudit();
        var gate = new OwnerSignedMergeGate(rig.Forges, new AcceptingOwnerVerifier(), audit);
        var merge = new MergeRequest(head, "fix(add): add instead of subtract (!" + pr.Number + ")", "Signed-off-by: Owner <owner@example.test>");
        var approval = PushFlow.Approval(pr, merge);

        // No agent scope is open: the gate's own owner scope picks the owner-class credential.
        await gate.MergeAsync(approval, merge, ct);

        Assert.Equal(rig.Gitlab.MergedBy[(int)pr.Number], (await SampleRepo.GitAsync(rig.Bare, ["rev-parse", "refs/heads/main"], ct)).Trim());
        Assert.Contains("echo $(($1 + $2))", await SampleRepo.GitAsync(rig.Bare, ["show", "main:src/add.sh"], ct), StringComparison.Ordinal);
        Assert.Contains("Signed-off-by: Owner <owner@example.test>", await SampleRepo.GitAsync(rig.Bare, ["log", "-1", "--format=%B", "main"], ct), StringComparison.Ordinal);
        Assert.Contains(audit.Entries, e => e.Kind == OwnerSignedMergeGate.MergedKind);
        var put = Assert.Single(rig.Gitlab.Requests, r => r.Method == "PUT");
        Assert.Equal(_ownerToken, put.Token);
        Assert.Contains("\"squash\":true", put.Body, StringComparison.Ordinal);
        Assert.Contains("\"sha\":\"" + head + "\"", put.Body, StringComparison.Ordinal);
        // Every read the gate made for the owner's signed instruction also carried the owner token; the agent's token made none of them.
        var afterHeadRead = rig.Gitlab.Requests.ToList();
        Assert.All(afterHeadRead.Skip(afterHeadRead.FindLastIndex(r => r.Method == "POST") + 2), r => Assert.Equal(_ownerToken, r.Token));

        // The same approval cannot merge twice: its nonce is spent, so nothing more reaches the forge.
        await Assert.ThrowsAsync<MergeNotApprovedException>(() => gate.MergeAsync(approval, merge, ct));
        Assert.Single(rig.Gitlab.Requests, r => r.Method == "PUT");
    }

    [Fact]
    public async Task An_agent_with_a_token_but_no_lease_for_the_project_is_refused_before_any_request_leaves()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(ct);
        Assert.SkipWhen(rig is null, "Needs Linux with git and sh (libgit2 trusts the stub certificate through OpenSSL).");
        await rig.CommitFixAsync(ct);

        using (GitLabAgentScope.Use("agent-2"))
        {
            await Assert.ThrowsAsync<GitCredentialUnavailableException>(() => rig.Transport.PushAsync(rig.Clone, _branch, ct));
            await Assert.ThrowsAsync<GitCredentialUnavailableException>(() => rig.Forges.Resolve("gitlab").GetPrAsync(new PrRef("gitlab", _project, 1), ct));
        }

        // Outside any agent scope nothing is leased either.
        await Assert.ThrowsAsync<GitCredentialUnavailableException>(() => rig.Transport.PushAsync(rig.Clone, _branch, ct));
        Assert.Empty(rig.Gitlab.Requests);
        Assert.Empty(rig.Gitlab.GitAuthorizations);
        Assert.DoesNotContain(_branch, await SampleRepo.GitAsync(rig.Bare, ["branch", "--list"], ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_github_repository_still_goes_to_the_github_source_and_never_gets_a_gitlab_token()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(ct);
        Assert.SkipWhen(rig is null, "Needs Linux with git and sh (libgit2 trusts the stub certificate through OpenSSL).");

        using var scope = GitLabAgentScope.Use(_agent);
        var source = rig.Services.GetRequiredService<IGitCredentialSource>();

        // The fallback here refuses everything, which stands for "no GitHub source bound": a GitLab token is not offered to GitHub.
        await Assert.ThrowsAsync<GitCredentialUnavailableException>(() => source.LeaseAsync(new RepoRef("github", "acme/sample"), GitOperation.Push, ct));
        using var lease = await source.LeaseAsync(new RepoRef("gitlab", _project), GitOperation.Push, ct);
        Assert.Equal(_agentToken, lease.Reveal());
    }
}
