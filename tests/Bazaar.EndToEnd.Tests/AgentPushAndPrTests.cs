using Bazaar.EndToEnd.Tests.Harness;
using Bazaar.Server.CodingGit;
using Bazaar.Server.Git;
using Bazaar.Server.Git.Merge;
using Bazaar.Testing.Postgres;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Gap 12 of GAPS.md: the agent's branch push and draft PR, then the owner-signed merge (docs/design/17 "Git workflow" and the push gate;
/// docs/design/21 "PR lifecycle", "Git operations"; docs/design/52 "Server contract"). A real <c>git push</c> over https with a leased
/// installation token lands in a real bare repository behind <see cref="StubGitHubServer"/>; the draft PR and the squash merge go through the
/// real GitHub forge provider and merge executor. No GitHub account, App key or network is involved.
/// </summary>
public sealed class AgentPushAndPrTests
{
    private const string _task = "fix-add";

    private static class NativeEnvironment
    {
#pragma warning disable SYSLIB1054, CA2101 // LibraryImport needs unsafe code, which this test project does not allow; the strings are marshalled as UTF-8 explicitly.
        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "setenv")]
        private static extern int SetEnv([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string name, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string value, int overwrite);
#pragma warning restore SYSLIB1054, CA2101

        public static void Set(string name, string value) => Assert.Equal(0, SetEnv(name, value, 1));
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly SampleRepo _repo;
        private readonly string _root;

        private Rig(SampleRepo repo, string root, StubGitHubServer github, PushFlow push, string worktreeKey)
        {
            _repo = repo;
            _root = root;
            Github = github;
            Push = push;
            WorktreeKey = worktreeKey;
        }

        public StubGitHubServer Github { get; }

        public PushFlow Push { get; }

        public string WorktreeKey { get; }

        public string Clone => _repo.MainPath;

        public string Bare => Github.BareRepoPath(PushFlow.Owner, PushFlow.Repo);

        public CodingWorktree Worktree => Push.Flow.Registry.Find(WorktreeKey)!;

        /// <summary>Builds a clone with a failing test, its bare remote behind the stub forge, and an agent worktree holding one committed fix.</summary>
        public static async Task<Rig?> CreateAsync(CancellationToken ct)
        {
            // The native TLS trust hook used below is the OpenSSL variable; Windows uses its own certificate store, so the test is Linux-only.
            if (!OperatingSystem.IsLinux())
            {
                return null;
            }

            var repo = await SampleRepo.TryCreateAsync(ct);
            if (repo is null)
            {
                return null;
            }

            var root = Path.Combine(Path.GetTempPath(), "bazaar-e2e-push-" + Guid.NewGuid().ToString("N"));
            var gitRoot = Path.Combine(root, "forge");
            var bare = Path.Combine(gitRoot, PushFlow.Owner, PushFlow.Repo + ".git");
            Directory.CreateDirectory(Path.GetDirectoryName(bare)!);
            await SampleRepo.GitAsync(root, ["clone", "-q", "--bare", repo.MainPath, bare], ct);
            await SampleRepo.GitAsync(bare, ["config", "http.receivepack", "true"], ct);

            var github = await StubGitHubServer.StartAsync(gitRoot, PushFlow.Token);
            var certificate = StubGitHubServer.CertificatePemPath;
            // libgit2 verifies the https server itself; it trusts the stub's one self-signed certificate through the standard OpenSSL variable.
            // .NET keeps its own copy of the environment on Unix, so the native library only sees the variable through libc.
            NativeEnvironment.Set("SSL_CERT_FILE", certificate);
            await SampleRepo.GitAsync(repo.MainPath, ["remote", "add", "origin", $"https://127.0.0.1:{github.Port}/{PushFlow.Owner}/{PushFlow.Repo}.git"], ct);

            var push = PushFlow.Create(repo.MainPath, Path.Combine(root, "share"), github);
            var open = await push.Flow.Workspace.OpenAsync("agent-1", _task, PushFlow.RepoId, Guid.NewGuid().ToString("D"), ct);
            await SampleRepo.ApplyAsync(open.Path, SampleRepo.FixDiff, ct);
            await push.Flow.Service.CommitAsync(
                push.Flow.Registry.Find(open.WorktreeKey)!,
                new CommitInput("fix(add): add instead of subtract", null, new ModelIdentity("claude-haiku-5-5", "noreply@bazaar.invalid")), ct);
            return new Rig(repo, root, github, push, open.WorktreeKey);
        }

        public async ValueTask DisposeAsync()
        {
            await Github.DisposeAsync();
            _repo.Dispose();
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task A_gate_that_wants_approval_stops_the_push_before_any_git_or_forge_call()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(ct);
        Assert.SkipWhen(rig is null, "Needs Linux with git and sh (libgit2 trusts the stub certificate through OpenSSL).");
        rig.Push.PushGate.Decision = PushDecision.NeedsApproval("tainted session");

        var ex = await Assert.ThrowsAsync<CodingGitException>(() =>
            rig.Push.Flow.Service.PushDraftPrAsync(rig.Worktree, new PushDraftPrInput("fix(add)", "Fixes the failing test."), ct));

        Assert.Equal(CodingGitError.PushNeedsApproval, ex.Error);
        Assert.Empty(rig.Github.Requests);
        Assert.Empty(rig.Github.GitAuthorizations);
        Assert.Empty(rig.Push.Credentials.Leases);
        Assert.DoesNotContain("agent/" + _task, await SampleRepo.GitAsync(rig.Bare, ["branch", "--list"], ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_agent_branch_is_pushed_over_https_with_the_leased_token_and_a_draft_pr_opens_on_it()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(ct);
        Assert.SkipWhen(rig is null, "Needs Linux with git and sh (libgit2 trusts the stub certificate through OpenSSL).");
        var local = (await SampleRepo.GitAsync(rig.Worktree.Path, ["rev-parse", "HEAD"], ct)).Trim();

        var pr = await rig.Push.Flow.Service.PushDraftPrAsync(rig.Worktree, new PushDraftPrInput("fix(add): add instead of subtract", "Fixes the failing test."), ct);

        // The branch is in the forge's repository at the agent's commit; its default branch did not move.
        Assert.Equal(local, (await SampleRepo.GitAsync(rig.Bare, ["rev-parse", "refs/heads/agent/" + _task], ct)).Trim());
        Assert.Equal("1", (await SampleRepo.GitAsync(rig.Bare, ["rev-list", "--count", "main.." + "agent/" + _task], ct)).Trim());
        Assert.Equal(1, (await SampleRepo.RunTestsAsync(rig.Clone, ct)).ExitCode);
        // The git client sent the installation token as the Basic password, and it was leased for a push on this one repository.
        // The first request is anonymous (git asks, the forge challenges with 401); every request after it carries the token as the Basic password.
        var authorizations = rig.Github.GitAuthorizations;
        Assert.Equal("", authorizations.First());
        Assert.All(authorizations.Skip(1), a => Assert.Equal(
            "x-access-token:" + PushFlow.Token, System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(a["Basic ".Length..]))));
        Assert.True(authorizations.Count >= 2);
        Assert.Contains((PushFlow.Owner + "/" + PushFlow.Repo, GitOperation.Push), rig.Push.Credentials.Leases);
        // One draft PR, head = the agent branch, base = main, opened with the token as a bearer.
        Assert.True(pr.IsDraft);
        var create = Assert.Single(rig.Github.Requests, r => r.Method == "POST");
        Assert.Contains("\"draft\":true", create.Body, StringComparison.Ordinal);
        Assert.Contains("\"head\":\"agent/" + _task + "\"", create.Body, StringComparison.Ordinal);
        Assert.Contains("\"base\":\"main\"", create.Body, StringComparison.Ordinal);
        Assert.Equal("Bearer " + PushFlow.Token, create.Authorization);
        Assert.Equal($"https://127.0.0.1:{rig.Github.Port}/acme/sample/pull/{pr.Number}", pr.Url);
    }

    [Fact]
    public async Task The_owner_signed_merge_squashes_the_agent_branch_into_main_and_a_replay_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(ct);
        Assert.SkipWhen(rig is null, "Needs Linux with git and sh (libgit2 trusts the stub certificate through OpenSSL).");
        var opened = await rig.Push.Flow.Service.PushDraftPrAsync(rig.Worktree, new PushDraftPrInput("fix(add): add instead of subtract", "Fixes the failing test."), ct);
        var pr = new PrRef("github", PushFlow.Owner + "/" + PushFlow.Repo, opened.Number);
        var forge = rig.Push.Forges.Resolve("github");
        var head = await forge.GetHeadShaAsync(pr, ct);
        Assert.Equal((await SampleRepo.GitAsync(rig.Bare, ["rev-parse", "refs/heads/agent/" + _task], ct)).Trim(), head);

        var merge = new MergeRequest(head, "fix(add): add instead of subtract (#" + opened.Number + ")", "Signed-off-by: Owner <owner@example.test>");
        var approval = PushFlow.Approval(pr, merge);
        await rig.Push.MergeGate.MergeAsync(approval, merge, ct);

        // main in the forge now holds one new squash commit, carrying the fix and the owner's sign-off line, parented on the old main.
        Assert.Equal(rig.Github.MergedBy[opened.Number], (await SampleRepo.GitAsync(rig.Bare, ["rev-parse", "refs/heads/main"], ct)).Trim());
        Assert.Equal("1", (await SampleRepo.GitAsync(rig.Bare, ["rev-list", "--count", "HEAD~1..HEAD"], ct)).Trim());
        Assert.Contains("echo $(($1 + $2))", await SampleRepo.GitAsync(rig.Bare, ["show", "main:src/add.sh"], ct), StringComparison.Ordinal);
        Assert.Contains("Signed-off-by: Owner <owner@example.test>", await SampleRepo.GitAsync(rig.Bare, ["log", "-1", "--format=%B", "main"], ct), StringComparison.Ordinal);
        Assert.Contains(rig.Push.Audit.Entries, e => e.Kind == OwnerSignedMergeGate.MergedKind);
        var put = Assert.Single(rig.Github.Requests, r => r.Method == "PUT");
        Assert.Contains("\"merge_method\":\"squash\"", put.Body, StringComparison.Ordinal);
        Assert.Contains("\"sha\":\"" + head + "\"", put.Body, StringComparison.Ordinal);

        // The same approval cannot merge twice: its nonce is spent, so nothing more reaches the forge.
        await Assert.ThrowsAsync<MergeNotApprovedException>(() => rig.Push.MergeGate.MergeAsync(approval, merge, ct));
        Assert.Single(rig.Github.Requests, r => r.Method == "PUT");
    }

    [Fact]
    public async Task A_merge_approved_for_an_old_head_is_refused_once_the_agent_pushes_again()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(ct);
        Assert.SkipWhen(rig is null, "Needs Linux with git and sh (libgit2 trusts the stub certificate through OpenSSL).");
        var opened = await rig.Push.Flow.Service.PushDraftPrAsync(rig.Worktree, new PushDraftPrInput("fix(add)", "Fixes the failing test."), ct);
        var pr = new PrRef("github", PushFlow.Owner + "/" + PushFlow.Repo, opened.Number);
        var oldHead = await rig.Push.Forges.Resolve("github").GetHeadShaAsync(pr, ct);
        var merge = new MergeRequest(oldHead, "fix(add)", "Signed-off-by: Owner <owner@example.test>");
        var approval = PushFlow.Approval(pr, merge);

        // A second commit and push moves the PR head after the owner approved the first.
        await File.AppendAllTextAsync(Path.Combine(rig.Worktree.Path, "src", "add.sh"), "# more\n", ct);
        await rig.Push.Flow.Service.CommitAsync(rig.Worktree, new CommitInput("chore: comment", null, new ModelIdentity("claude-haiku-5-5", "noreply@bazaar.invalid")), ct);
        await rig.Push.Flow.Service.PushDraftPrAsync(rig.Worktree, new PushDraftPrInput("fix(add)", "Fixes the failing test."), ct);

        var ex = await Assert.ThrowsAsync<MergeNotApprovedException>(() => rig.Push.MergeGate.MergeAsync(approval, merge, ct));
        Assert.Equal("head_moved", ex.Code);
        Assert.DoesNotContain(rig.Github.Requests, r => r.Method == "PUT");
        Assert.Equal(1, (await SampleRepo.RunTestsAsync(rig.Clone, ct)).ExitCode);
    }
}
