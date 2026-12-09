namespace Bazaar.Server.Playtest.Vms;

/// <summary>Settings of the VM guest provider (<c>Bazaar:Playtest:Vms</c>). Every value has a safe shipped default.</summary>
public sealed record PlaytestVmsSettings
{
    /// <summary>Absolute guest path of the project root. It must be the guest's first allowed root, because directory listings are relative to it.</summary>
    public string ProjectRoot { get; init; } = "/work/playtest";

    /// <summary>How long to wait for the sandbox guest's channel after the VM is running.</summary>
    public TimeSpan GuestWait { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How often to look for the channel while waiting.</summary>
    public TimeSpan GuestPoll { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>A guest idle for this long is retired on the next provider call.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Most files a build may have.</summary>
    public int MaxFiles { get; init; } = 100_000;

    /// <summary>Largest file read back from a guest into memory.</summary>
    public long MaxReadBytes { get; init; } = 64L * 1024 * 1024;

    internal PlaytestVmsSettings Validated()
    {
        if (string.IsNullOrWhiteSpace(ProjectRoot) || !ProjectRoot.StartsWith('/') || ProjectRoot.Contains("..", StringComparison.Ordinal) || ProjectRoot.Contains('\\', StringComparison.Ordinal))
            throw new ArgumentException("ProjectRoot must be an absolute guest path with '/' separators and no '..'.");
        if (GuestWait <= TimeSpan.Zero || GuestPoll <= TimeSpan.Zero || IdleTimeout <= TimeSpan.Zero || MaxFiles < 1 || MaxReadBytes < 1)
            throw new ArgumentException("Playtest VM settings must be positive.");
        return this with { ProjectRoot = ProjectRoot.TrimEnd('/') is { Length: > 0 } t ? t : "/" };
    }
}
