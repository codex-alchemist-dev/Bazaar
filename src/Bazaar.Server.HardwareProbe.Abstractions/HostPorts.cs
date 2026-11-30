namespace Bazaar.Server.HardwareProbe;

/// <summary>What a process run produced. A missing tool is <see cref="Started"/> false, not an exception (doc 74 section 5.2 subprocess rule).</summary>
/// <param name="Started">False when the program was not found or could not start.</param>
/// <param name="TimedOut">True when the timeout killed it.</param>
/// <param name="ExitCode">The exit code, or -1 when it did not run to completion.</param>
/// <param name="StdOut">Standard output text, length-capped by the runner.</param>
public sealed record ProcessOutput(bool Started, bool TimedOut, int ExitCode, string StdOut)
{
    /// <summary>The tool is not installed.</summary>
    public static ProcessOutput Missing { get; } = new(false, false, -1, string.Empty);

    /// <summary>True when the program ran, finished in time and exited 0.</summary>
    public bool Succeeded => Started && !TimedOut && ExitCode == 0;
}

/// <summary>
/// Runs an external program with a fixed argument vector and a timeout (doc 74 section 5.2: no shell string building, no user input in
/// the command line, a missing tool degrades to no facts). Providers take this port so tests run with fakes.
/// </summary>
public interface IProcessRunner
{
    /// <summary>Runs <paramref name="executable"/> with <paramref name="arguments"/>. Never throws for a missing tool or a timeout.</summary>
    Task<ProcessOutput> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct);
}

/// <summary>Read-only access to host files and directories, so Linux parsing is testable without a real <c>/proc</c>.</summary>
public interface IHostFileReader
{
    /// <summary>The text of a file, or null when it does not exist or cannot be read.</summary>
    Task<string?> ReadTextAsync(string path, CancellationToken ct);

    /// <summary>True when the path exists as a file or device node.</summary>
    bool Exists(string path);

    /// <summary>Names (not paths) of the entries of a directory, or empty when it does not exist.</summary>
    IReadOnlyList<string> List(string directory);
}
