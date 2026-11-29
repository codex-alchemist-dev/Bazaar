namespace Bazaar.Server.Git.GitHub;

/// <summary>
/// An ambient GitHub App installation for the calls made inside it. The neutral forge contract carries no installation id, so by
/// default the host's credential source maps a repository to its installation through <see cref="IGitRepositoryDirectory"/>. A
/// caller that already holds an installation (an agent acting under its own App, the events poller's configured installation) wraps
/// its calls in <see cref="Use"/>, and the credential source leases for that installation instead. The scope carries a number, never
/// a token.
/// </summary>
public static class GitHubInstallationScope
{
    private static readonly AsyncLocal<long?> _current = new();

    /// <summary>The installation id of the innermost scope on this async flow, or null when none is open.</summary>
    public static long? Current => _current.Value;

    /// <summary>Opens a scope for <paramref name="installationId"/>. A non-positive id opens none. Dispose restores the outer scope.</summary>
    public static IDisposable Use(long installationId)
    {
        var previous = _current.Value;
        if (installationId > 0)
        {
            _current.Value = installationId;
        }

        return new Restore(previous);
    }

    private sealed class Restore(long? previous) : IDisposable
    {
        public void Dispose() => _current.Value = previous;
    }
}
