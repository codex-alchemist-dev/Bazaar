using Bazaar.Server.Git.LibGit2;
using LibGit2Sharp;

namespace Bazaar.Server.Git.LibGit2.Tests;

/// <summary>Credential source that records each lease and hands out a known secret.</summary>
internal sealed class RecordingCredentials : IGitCredentialSource
{
    public const string Secret = "s3cr3t-token-value-xyz";

    public List<(RepoRef Repo, GitOperation Operation, GitCredential Credential)> Leases { get; } = [];

    public Task<GitCredential> LeaseAsync(RepoRef repo, GitOperation operation, CancellationToken cancellationToken)
    {
        var credential = new GitCredential("x-access-token", Secret, DateTimeOffset.UtcNow.AddMinutes(5));
        Leases.Add((repo, operation, credential));
        return Task.FromResult(credential);
    }
}

/// <summary>A bare remote, a clone with a seed commit on main and the engine's repo marker. Removed on dispose.</summary>
internal sealed class RemoteFixture : IDisposable
{
    public static readonly RepoRef Repo = new("github", "acme/widgets");

    public RemoteFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "bazaar-git-remote-" + Guid.NewGuid().ToString("N"));
        BareRoot = Path.Combine(Root, "remote.git");
        CloneRoot = Path.Combine(Root, "clone");
        Directory.CreateDirectory(Root);

        Repository.Init(BareRoot, isBare: true);
        File.WriteAllText(Path.Combine(BareRoot, "HEAD"), "ref: refs/heads/main\n");
        Repository.Init(CloneRoot);
        File.WriteAllText(Path.Combine(CloneRoot, ".git", "HEAD"), "ref: refs/heads/main\n");
        using (var clone = new Repository(CloneRoot))
        {
            File.WriteAllText(Path.Combine(CloneRoot, "README.md"), "hello\n");
            Commands.Stage(clone, "README.md");
            var sig = new Signature("Seed", "seed@test.invalid", DateTimeOffset.UtcNow);
            clone.Commit("seed", sig, sig);
            clone.Network.Remotes.Add("origin", BareRoot);
            clone.Network.Push(clone.Network.Remotes["origin"], "refs/heads/main:refs/heads/main", new PushOptions());
        }

        File.WriteAllLines(Path.Combine(CloneRoot, ".git", "bazaar-repo"), [Repo.Provider, Repo.FullName]);
        Credentials = new RecordingCredentials();
        Locks = new SemaphoreSlim(1, 1);
        Transport = new LibGit2RemoteTransport(Credentials, new LibGit2RemoteOptions(), LockAsync);
    }

    public string Root { get; }

    public string BareRoot { get; }

    public string CloneRoot { get; }

    public RecordingCredentials Credentials { get; }

    public SemaphoreSlim Locks { get; }

    public LibGit2RemoteTransport Transport { get; }

    /// <summary>Adds one commit to <paramref name="branch"/> in the clone, creating the branch when it does not exist.</summary>
    public void CommitOnBranch(string branch, string file)
    {
        using var clone = new Repository(CloneRoot);
        Commands.Checkout(clone, clone.Branches[branch] ?? clone.CreateBranch(branch));
        File.WriteAllText(Path.Combine(CloneRoot, file), file);
        Commands.Stage(clone, file);
        var sig = new Signature("Agent", "agent@test.invalid", DateTimeOffset.UtcNow);
        clone.Commit($"work {file}", sig, sig);
    }

    private async Task<IDisposable> LockAsync(string key, CancellationToken ct)
    {
        await Locks.WaitAsync(ct);
        return new Releaser(Locks);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    public void Dispose()
    {
        if (!Directory.Exists(Root))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(Root, recursive: true);
    }
}

public class RemoteTransportTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Push_sends_the_branch_to_the_bare_remote_and_disposes_the_credential()
    {
        using var fixture = new RemoteFixture();
        fixture.CommitOnBranch("agent/push", "work.txt");

        await fixture.Transport.PushAsync(fixture.CloneRoot, "agent/push", Ct);

        using var bare = new Repository(fixture.BareRoot);
        Assert.NotNull(bare.Branches["agent/push"]);
        var lease = Assert.Single(fixture.Credentials.Leases);
        Assert.Equal(GitOperation.Push, lease.Operation);
        Assert.Equal(RemoteFixture.Repo, lease.Repo);
        Assert.Throws<ObjectDisposedException>(() => lease.Credential.Reveal());
    }

    [Fact]
    public async Task Fetch_leases_a_read_credential_and_completes()
    {
        using var fixture = new RemoteFixture();

        await fixture.Transport.FetchAsync(fixture.CloneRoot, Ct);

        var lease = Assert.Single(fixture.Credentials.Leases);
        Assert.Equal(GitOperation.Read, lease.Operation);
        Assert.Throws<ObjectDisposedException>(() => lease.Credential.Reveal());
    }

    [Fact]
    public async Task Failed_push_never_leaks_the_secret_and_still_disposes_the_credential()
    {
        using var fixture = new RemoteFixture();
        fixture.CommitOnBranch("agent/broken", "work.txt");
        using (var clone = new Repository(fixture.CloneRoot))
        {
            clone.Network.Remotes.Remove("origin");
            clone.Network.Remotes.Add("origin", Path.Combine(fixture.Root, "does-not-exist.git"));
        }

        var ex = await Assert.ThrowsAsync<GitRemoteException>(() => fixture.Transport.PushAsync(fixture.CloneRoot, "agent/broken", Ct));

        Assert.DoesNotContain(RecordingCredentials.Secret, ex.ToString(), StringComparison.Ordinal);
        Assert.Null(ex.InnerException);
        var lease = Assert.Single(fixture.Credentials.Leases);
        Assert.Throws<ObjectDisposedException>(() => lease.Credential.Reveal());
    }

    [Fact]
    public async Task Rejected_non_fast_forward_push_reports_without_the_secret()
    {
        using var fixture = new RemoteFixture();
        fixture.CommitOnBranch("agent/ff", "one.txt");
        await fixture.Transport.PushAsync(fixture.CloneRoot, "agent/ff", Ct);

        using (var bare = new Repository(fixture.BareRoot))
        {
            var sig = new Signature("Other", "other@test.invalid", DateTimeOffset.UtcNow);
            var tree = bare.Lookup<Commit>(bare.Branches["main"].Tip.Sha)!.Tree;
            var diverged = bare.ObjectDatabase.CreateCommit(sig, sig, "diverged", tree, [], false);
            bare.Refs.UpdateTarget(bare.Refs["refs/heads/agent/ff"], diverged.Id);
        }

        fixture.CommitOnBranch("agent/ff", "two.txt");
        var ex = await Assert.ThrowsAsync<GitRemoteException>(() => fixture.Transport.PushAsync(fixture.CloneRoot, "agent/ff", Ct));
        Assert.DoesNotContain(RecordingCredentials.Secret, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("master")]
    [InlineData("MAIN")]
    public async Task Push_to_a_protected_branch_is_refused_before_any_lease(string branch)
    {
        using var fixture = new RemoteFixture();

        await Assert.ThrowsAsync<GitRemoteException>(() => fixture.Transport.PushAsync(fixture.CloneRoot, branch, Ct));

        Assert.Empty(fixture.Credentials.Leases);
    }

    [Fact]
    public async Task Push_refuses_a_checkout_without_the_engine_marker()
    {
        using var fixture = new RemoteFixture();
        fixture.CommitOnBranch("agent/unmarked", "work.txt");
        File.Delete(Path.Combine(fixture.CloneRoot, ".git", "bazaar-repo"));

        await Assert.ThrowsAsync<GitRemoteException>(() => fixture.Transport.PushAsync(fixture.CloneRoot, "agent/unmarked", Ct));

        Assert.Empty(fixture.Credentials.Leases);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-bad")]
    [InlineData("a..b")]
    [InlineData("has space")]
    [InlineData("x.lock")]
    public async Task Push_rejects_unsafe_branch_names(string branch)
    {
        using var fixture = new RemoteFixture();

        await Assert.ThrowsAnyAsync<Exception>(() => fixture.Transport.PushAsync(fixture.CloneRoot, branch, Ct));

        Assert.Empty(fixture.Credentials.Leases);
    }
}
