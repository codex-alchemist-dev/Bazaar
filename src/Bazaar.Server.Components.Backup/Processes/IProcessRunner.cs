namespace Bazaar.Server.Components.Backup.Processes;

/// <summary>
/// Captured result of one external process. Output is for logs and error text only, capped per stream with a truncation marker.
/// <see cref="TimedOut"/> is the typed timeout result: the whole process tree was killed at the time limit and the exit code is -1.
/// </summary>
public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError)
{
    /// <summary>The run hit its time limit and the process tree was killed.</summary>
    public bool TimedOut { get; init; }

    /// <summary>At least one output stream was cut at the size cap.</summary>
    public bool OutputTruncated { get; init; }
}

/// <summary>
/// Runs an external tool with an argument list (never a shell string). Environment values may name files, such as a
/// restic password file, but must not carry secret values in arguments.
/// </summary>
public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken ct);
}

/// <summary>A tool exited non-zero or hit its time limit. The message names the tool and exit code, never its arguments.</summary>
public sealed class ProcessFailedException : Exception
{
    /// <summary>Creates the exception for a tool that exited with <paramref name="exitCode"/>.</summary>
    public ProcessFailedException(string tool, int exitCode, string stdErr)
        : base($"{tool} exited with code {exitCode}: {Trim(stdErr)}")
    {
    }

    private ProcessFailedException(string tool, string stdErr)
        : base($"{tool} timed out and its process tree was killed: {Trim(stdErr)}")
    {
        TimedOut = true;
    }

    /// <summary>The tool hit its time limit (the typed timeout failure).</summary>
    public bool TimedOut { get; }

    /// <summary>Builds the failure for a non-zero or timed-out <paramref name="result"/>.</summary>
    public static ProcessFailedException From(string tool, ProcessResult result) =>
        result.TimedOut ? new ProcessFailedException(tool, result.StandardError) : new ProcessFailedException(tool, result.ExitCode, result.StandardError);

    private static string Trim(string text) => text.Length <= 500 ? text.Trim() : text[..500].Trim();
}
