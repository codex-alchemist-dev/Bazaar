using System.Collections.Concurrent;
using LibGit2Sharp;

namespace Bazaar.Server.Git.LibGit2;

/// <summary>Options for the LibGit2 remote transport. <see cref="RemoteName"/> is the remote that fetches and pushes use.</summary>
public sealed record LibGit2RemoteOptions
{
    public string RemoteName { get; init; } = "origin";

    /// <summary>The default branch of a repo when the host knows it; when null the transport reads the clone's remote HEAD.</summary>
    public Func<RepoRef, string?>? DefaultBranch { get; init; }
}

/// <summary>A git remote failed or was refused. The message never carries a credential.</summary>
public class GitRemoteException(string message) : Exception(message);

/// <summary>
/// Fetch and push over LibGit2 (ported from the retired Git engine, doc 52). Every call takes the repo's lock through
/// <c>acquireLock</c>, leases a short-lived credential for the repo, and scrubs the secret from every error message.
/// </summary>
/// <remarks>
/// The repository identity comes from the <c>bazaar-repo</c> marker in the git directory: line 1 is the provider id,
/// line 2 the full name. A checkout without the marker is refused, because its remote cannot be leased for.
/// Pushes to <c>main</c>, <c>master</c> and the default branch are refused, and only the checked-out branch can be pushed.
/// </remarks>
public sealed class LibGit2RemoteTransport(IGitCredentialSource credentials, LibGit2RemoteOptions options) : IGitRemoteTransport
{
    private const string _repoMarkerFile = "bazaar-repo";
    private const int _maxBranchLength = 200;
    private static readonly string[] _protectedBranches = ["main", "master"];

    private readonly IGitCredentialSource _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
    private readonly LibGit2RemoteOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    /// <summary>Fetches the configured remote's refspecs into the repository at <paramref name="repoPath"/>.</summary>
    public async Task FetchAsync(string repoPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(repoPath);
        var root = Path.GetFullPath(repoPath);

        using var _ = await AcquireAsync(root, cancellationToken).ConfigureAwait(false);
        var repo = ReadRepoRef(root);
        using var credential = await _credentials.LeaseAsync(repo, GitOperation.Read, cancellationToken).ConfigureAwait(false);
        var secret = credential.Reveal();
        await Task.Run(
            () =>
            {
                try
                {
                    using var git = new Repository(root);
                    var remote = git.Network.Remotes[_options.RemoteName]
                        ?? throw new GitRemoteException($"Remote '{_options.RemoteName}' is not configured.");
                    var attempts = 0;
                    var fetchOptions = new FetchOptions
                    {
                        CredentialsProvider = (_, _, _) => LeaseCredentials(credential, secret, ref attempts),
                    };
                    Commands.Fetch(git, remote.Name, remote.FetchRefSpecs.Select(r => r.Specification), fetchOptions, null);
                }
                catch (LibGit2SharpException ex)
                {
                    throw new GitRemoteException($"Fetch failed: {Scrub(ex.Message, secret)}");
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Pushes <paramref name="branch"/> of the checkout at <paramref name="checkoutPath"/> to the same branch on the remote.</summary>
    public async Task PushAsync(string checkoutPath, string branch, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(checkoutPath);
        ArgumentException.ThrowIfNullOrEmpty(branch);
        ValidateBranch(branch);
        var workdir = Path.GetFullPath(checkoutPath);

        using var _ = await AcquireAsync(workdir, cancellationToken).ConfigureAwait(false);
        var repo = await Task.Run(() => ReadChecks(workdir, branch), cancellationToken).ConfigureAwait(false);

        using var credential = await _credentials.LeaseAsync(repo, GitOperation.Push, cancellationToken).ConfigureAwait(false);
        var secret = credential.Reveal();
        await Task.Run(
            () =>
            {
                try
                {
                    using var git = new Repository(workdir);
                    var remote = git.Network.Remotes[_options.RemoteName]
                        ?? throw new GitRemoteException($"Remote '{_options.RemoteName}' is not configured.");
                    string? rejected = null;
                    var attempts = 0;
                    var pushOptions = new PushOptions
                    {
                        CredentialsProvider = (_, _, _) => LeaseCredentials(credential, secret, ref attempts),
                        OnPushStatusError = e => rejected = e.Message,
                    };
                    git.Network.Push(remote, $"refs/heads/{branch}:refs/heads/{branch}", pushOptions);
                    if (rejected is not null)
                    {
                        throw new GitRemoteException($"The remote rejected the push of '{branch}': {rejected}");
                    }
                }
                catch (LibGit2SharpException ex)
                {
                    // Drop the inner exception: native messages can echo URLs and headers.
                    throw new GitRemoteException($"Push of '{branch}' failed: {Scrub(ex.Message, secret)}");
                }
                catch (GitRemoteException ex) when (ex.Message.Contains(secret, StringComparison.Ordinal))
                {
                    throw new GitRemoteException(Scrub(ex.Message, secret));
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Fetch and push on one checkout run one at a time. Vault merges take their own checkout lock, so a push never runs inside a merge's lock.</summary>
    private async Task<IDisposable> AcquireAsync(string key, CancellationToken cancellationToken)
    {
        var gate = _locks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Releaser(gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    private static RepoRef ReadRepoRef(string root)
    {
        if (!Repository.IsValid(root))
        {
            throw new GitRemoteException($"'{root}' is not a git repository.");
        }

        using var git = new Repository(root);
        var markerPath = Path.Combine(git.Info.Path, _repoMarkerFile);
        var marker = File.Exists(markerPath) ? File.ReadAllLines(markerPath) : [];
        if (marker.Length < 2 || marker[0].Length == 0 || marker[1].Length == 0)
        {
            throw new GitRemoteException("The checkout was not created by the git engine, so its repository is unknown.");
        }

        return new RepoRef(marker[0], marker[1]);
    }

    private RepoRef ReadChecks(string workdir, string branch)
    {
        var repo = ReadRepoRef(workdir);
        if (_protectedBranches.Contains(branch, StringComparer.OrdinalIgnoreCase))
        {
            throw new GitRemoteException($"Pushing to '{branch}' is refused: agents never push to a default branch.");
        }

        using var git = new Repository(workdir);
        var defaultBranch = _options.DefaultBranch?.Invoke(repo) ?? RemoteDefaultBranch(git);
        if (defaultBranch is not null && string.Equals(defaultBranch, branch, StringComparison.Ordinal))
        {
            throw new GitRemoteException($"Pushing to the default branch '{branch}' is refused.");
        }

        var local = git.Branches[branch] ?? throw new GitRemoteException($"Branch '{branch}' does not exist in the checkout.");
        if (!git.Head.CanonicalName.Equals(local.CanonicalName, StringComparison.Ordinal))
        {
            throw new GitRemoteException($"The checkout has '{git.Head.FriendlyName}' checked out, not '{branch}'.");
        }

        return repo;
    }

    private string? RemoteDefaultBranch(Repository git)
    {
        var head = git.Refs[$"refs/remotes/{_options.RemoteName}/HEAD"];
        var prefix = $"refs/remotes/{_options.RemoteName}/";
        return head?.TargetIdentifier is { } target && target.StartsWith(prefix, StringComparison.Ordinal)
            ? target[prefix.Length..]
            : null;
    }

    private static UsernamePasswordCredentials LeaseCredentials(GitCredential credential, string secret, ref int attempts)
    {
        // libgit2 calls again after a bad login; stop after one try instead of looping.
        if (Interlocked.Increment(ref attempts) > 1)
        {
            throw new GitRemoteException("The remote rejected the credential.");
        }

        return new UsernamePasswordCredentials { Username = credential.Username, Password = secret };
    }

    private static string Scrub(string text, string secret) =>
        secret.Length == 0 ? text : text.Replace(secret, "***", StringComparison.Ordinal);

    internal static void ValidateBranch(string name)
    {
        var bad = string.IsNullOrWhiteSpace(name)
            || name.Length > _maxBranchLength
            || name[0] is '-' or '/' or '.'
            || name[^1] is '/' or '.'
            || name.Contains("..", StringComparison.Ordinal)
            || name.Contains("//", StringComparison.Ordinal)
            || name.Contains("@{", StringComparison.Ordinal)
            || name.Contains("/.", StringComparison.Ordinal)
            || name.EndsWith(".lock", StringComparison.Ordinal)
            || name.Contains(".lock/", StringComparison.Ordinal)
            || name is "@" or "HEAD"
            || name.Any(c => char.IsControl(c) || c is ' ' or '~' or '^' or ':' or '?' or '*' or '[' or '\\' or '\u007f')
            || Path.IsPathRooted(name);
        if (bad)
        {
            throw new GitRemoteException($"'{name}' is not an acceptable branch name.");
        }
    }
}
