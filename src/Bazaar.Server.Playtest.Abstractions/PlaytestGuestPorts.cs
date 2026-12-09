namespace Bazaar.Server.Playtest.Abstractions;

/// <summary>One entry of a guest directory listing.</summary>
/// <param name="Name">Entry name, no separators.</param>
/// <param name="Size">Byte size of a file; 0 for a directory.</param>
/// <param name="IsDirectory">True for a directory.</param>
public sealed record PlaytestGuestEntry(string Name, long Size, bool IsDirectory);

/// <summary>The outcome of one guest process (docs/design/26-fun-systems.md section 7, "Playtest Tier A host binding").</summary>
/// <param name="ExitCode">Exit code; meaningless when <paramref name="TimedOut"/>.</param>
/// <param name="TimedOut">True when the guest killed the process for exceeding its timeout.</param>
public sealed record PlaytestGuestExecResult(int ExitCode, bool TimedOut);

/// <summary>
/// The narrow view of one sandbox guest that the Tier A host needs: run a process, list a directory, read a file. Paths are relative to the
/// guest project root. A real adapter bridges the VM guest channel (doc 16); tests bind a fake.
/// </summary>
public interface IPlaytestGuest
{
    /// <summary>
    /// Runs a process in the project root. <paramref name="onStdout"/> receives each stdout chunk in order; returning false asks the guest to
    /// kill the process (the host does this when output passes its cap). The guest kills the whole tree when <paramref name="timeout"/> elapses.
    /// </summary>
    Task<PlaytestGuestExecResult> ExecAsync(
        IReadOnlyList<string> argv, TimeSpan timeout, Func<string, bool> onStdout, CancellationToken cancellationToken);

    /// <summary>Lists one directory, not recursive. An empty path is the project root.</summary>
    Task<IReadOnlyList<PlaytestGuestEntry>> ListAsync(string relativeDir, CancellationToken cancellationToken);

    /// <summary>Opens a file for reading. The caller disposes the stream.</summary>
    Task<Stream> OpenReadAsync(string relativePath, CancellationToken cancellationToken);
}

/// <summary>
/// Hands out the sandbox guest that holds one build. The guest is stable for a build ref while a run is active (the project hash is read
/// before and after the run on the same guest); the provider owns its lifetime and teardown. A provider registers only when the VM
/// module can give a guest with no secrets and egress denied.
/// </summary>
public interface IPlaytestGuestProvider
{
    /// <summary>What the provider's guests are attested to be. The runner refuses a host whose profile does not satisfy <see cref="HostProfile.Required"/>.</summary>
    HostProfile Profile { get; }

    Task<IPlaytestGuest> GetGuestAsync(string buildRef, CancellationToken cancellationToken);
}
