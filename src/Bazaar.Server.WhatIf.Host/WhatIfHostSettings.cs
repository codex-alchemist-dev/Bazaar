namespace Bazaar.Server.WhatIf.Host;

/// <summary>Settings of the sandbox flow (<c>Bazaar:WhatIf:Host</c>, docs/design/26 section 3). Every value has a safe shipped default.</summary>
public sealed record WhatIfHostSettings
{
    /// <summary>Absolute guest path of the repository checkout. It must be inside the guest's first allowed root.</summary>
    public string RepoPath { get; init; } = "/work/repo";

    /// <summary>The CI command, program first. Exit code 0 is a pass.</summary>
    public IReadOnlyList<string> CiCommand { get; init; } = ["dotnet", "test"];

    public TimeSpan CiTimeout { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Limit for each git command run in the guest.</summary>
    public TimeSpan GitTimeout { get; init; } = TimeSpan.FromMinutes(2);

    public TimeSpan GuestWait { get; init; } = TimeSpan.FromMinutes(2);

    public TimeSpan GuestPoll { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Largest bundle read from a guest.</summary>
    public long BundleMaxBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>Largest output kept from one guest command.</summary>
    public int MaxOutputChars { get; init; } = 1024 * 1024;

    internal WhatIfHostSettings Validated()
    {
        if (string.IsNullOrWhiteSpace(RepoPath) || !RepoPath.StartsWith('/') || RepoPath.Contains("..", StringComparison.Ordinal) || RepoPath.Contains('\\', StringComparison.Ordinal))
            throw new ArgumentException("RepoPath must be an absolute guest path with '/' separators and no '..'.");
        if (CiCommand.Count == 0 || CiCommand.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("CiCommand must name a program.");
        if (CiTimeout <= TimeSpan.Zero || GitTimeout <= TimeSpan.Zero || GuestWait <= TimeSpan.Zero || GuestPoll <= TimeSpan.Zero || BundleMaxBytes < 1 || MaxOutputChars < 1)
            throw new ArgumentException("What If host settings must be positive.");
        return this with { RepoPath = RepoPath.TrimEnd('/') is { Length: > 0 } t ? t : "/" };
    }
}
