namespace Bazaar.Server.SealedGit;

/// <summary>Settings of sealed git (doc 61 Q1).</summary>
public sealed class SealedGitOptions
{
    /// <summary>Where the short-lived plaintext copy is made, owner-only. Point it at tmpfs or the encrypted volume (doc 63). Required: when null every operation that needs a plaintext copy throws and nothing is written (fail closed); the system temp folder is never used.</summary>
    public string? TempRoot { get; init; }

    /// <summary>Absolute path of the git executable for <see cref="GitCommand"/> callers; null resolves <c>git</c> on PATH.</summary>
    public string? GitPath { get; init; }

    /// <summary>How long a git operation waits for the scope lease (the cross-process lock over a whole materialise, work, reseal cycle) before it throws <see cref="TimeoutException"/>. Default 2 minutes.</summary>
    public TimeSpan LeaseTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>The longest one git process may run before its process tree is killed and the call fails (weekly audit W5). Default 10 minutes; must be positive.</summary>
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>The most characters kept from each of git's stdout and stderr. A git process that writes more is killed and the call fails, so a listing that is parsed is never cut silently. Default 32 Mi; must be positive.</summary>
    public int CommandOutputMaxChars { get; init; } = 32 * 1024 * 1024;
}
