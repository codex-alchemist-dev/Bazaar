using System.ComponentModel;
using System.Diagnostics;
using Bazaar.Server.Processes;

namespace Bazaar.Components.ManagedPostgres;

/// <summary>
/// Runs PostgreSQL tools with System.Diagnostics.Process. Arguments go through ArgumentList, so nothing is shell-parsed. A tool run is bounded
/// (weekly audit 2026-12-14, W7; docs/design/16 "Bounded host commands"): past its time limit, or over its output cap on one stream, the tool's tree is
/// killed and the run throws <see cref="PostgresProcessException"/>. Long-lived children (<see cref="Start"/>) are the postmaster and run until stopped.
/// </summary>
public sealed class ProcessPostgresCommandRunner : IPostgresCommandRunner
{
    private static readonly TimeSpan _attachedPollInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>The shipped limit of one tool run: a restore or a dump of a large cluster can take hours; nothing runs forever.</summary>
    public static readonly BoundedProcessOptions DefaultCommandLimits = new(TimeSpan.FromHours(2), 64 * 1024 * 1024);

    private readonly Func<int, string?> _processNameOf;
    private readonly BoundedProcessOptions _commandLimits;

    public ProcessPostgresCommandRunner()
        : this(ReadProcessName)
    {
    }

    /// <summary>Test seam: resolves a pid to its process name, or null when no such process exists.</summary>
    public ProcessPostgresCommandRunner(Func<int, string?> processNameOf)
        : this(processNameOf, null)
    {
    }

    /// <summary>Runs tools with the given limits; null keeps <see cref="DefaultCommandLimits"/>.</summary>
    public ProcessPostgresCommandRunner(Func<int, string?> processNameOf, BoundedProcessOptions? commandLimits)
    {
        ArgumentNullException.ThrowIfNull(processNameOf);
        _processNameOf = processNameOf;
        _commandLimits = (commandLimits ?? DefaultCommandLimits).Validated();
    }

    /// <inheritdoc />
    public async Task<PostgresCommandResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? environment = null,
        string? workingDirectory = null,
        string? standardInput = null)
    {
        var startInfo = CreateStartInfo(fileName, arguments);
        if (environment is not null)
        {
            foreach (var (name, value) in environment)
            {
                startInfo.Environment[name] = value;
            }
        }

        if (workingDirectory is not null)
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.RedirectStandardInput = standardInput is not null;

        using var process = StartProcess(fileName, startInfo);
        var result = await BoundedProcess.RunAsync(process, _commandLimits, cancellationToken, standardInput).ConfigureAwait(false);
        if (result.TimedOut)
        {
            throw new PostgresProcessException($"'{fileName}' passed its {_commandLimits.Timeout} limit and was killed.");
        }

        if (result.OutputExceeded)
        {
            throw new PostgresProcessException($"'{fileName}' wrote more than {_commandLimits.MaxOutputChars} characters to one stream and was killed.");
        }

        return new PostgresCommandResult(result.ExitCode, result.StandardOutput + result.StandardError);
    }

    /// <inheritdoc />
    public IPostgresChild Start(string fileName, IReadOnlyList<string> arguments)
    {
        var process = StartProcess(fileName, CreateStartInfo(fileName, arguments));
        return new ProcessChild(process);
    }

    /// <inheritdoc />
    public IPostgresChild Attach(int processId) => new AttachedChild(processId, this);

    /// <inheritdoc />
    public bool IsProcessAlive(int processId) => IsAlive(processId);

    /// <summary>True for the PostgreSQL server process names (postgres, postmaster, with or without .exe).</summary>
    public static bool IsPostgresName(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        var stem = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return stem.Equals("postgres", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("postmaster", StringComparison.OrdinalIgnoreCase);
    }

    private static ProcessStartInfo CreateStartInfo(string fileName, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    private static Process StartProcess(string fileName, ProcessStartInfo startInfo)
    {
        try
        {
            return Process.Start(startInfo) ?? throw new PostgresProcessException($"Could not start '{fileName}'.");
        }
        catch (Win32Exception ex)
        {
            throw new PostgresProcessException($"Could not start '{fileName}': {ex.Message}", ex);
        }
    }

    // A pid alone proves nothing: after a crash the OS may hand the same number to an unrelated process, so a live pid
    // counts as the cluster only when it is also named postgres. Anything else is treated as gone and never signalled.
    private bool IsAlive(int processId) => IsPostgresName(_processNameOf(processId));

    private static string? ReadProcessName(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.HasExited ? null : process.ProcessName;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (Win32Exception)
        {
            // The process exists but its name is unreadable (access denied): not something this runner may treat as ours.
            return null;
        }
    }

    private sealed class ProcessChild(Process process) : IPostgresChild
    {
        // Read once while the process object is live: Process.Id throws after Dispose, and callers log it on the way out.
        private readonly int _processId = process.Id;

        public int ProcessId => _processId;

        public bool HasExited => process.HasExited;

        public async Task<int> WaitForExitAsync(CancellationToken cancellationToken)
        {
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode;
        }

        public void Kill()
        {
            try
            {
                process.Kill(entireProcessTree: false);
            }
            catch (InvalidOperationException)
            {
                return;
            }
        }

        public void Dispose() => process.Dispose();
    }

    private sealed class AttachedChild(int processId, ProcessPostgresCommandRunner owner) : IPostgresChild
    {
        public int ProcessId { get; } = processId;

        public bool HasExited => !owner.IsAlive(ProcessId);

        public async Task<int> WaitForExitAsync(CancellationToken cancellationToken)
        {
            while (owner.IsAlive(ProcessId))
            {
                await Task.Delay(_attachedPollInterval, cancellationToken);
            }

            return -1;
        }

        public void Kill()
        {
            // Re-verify at kill time: the pid may have been recycled since it was attached.
            if (!owner.IsAlive(ProcessId))
            {
                return;
            }

            try
            {
                using var process = Process.GetProcessById(ProcessId);
                process.Kill(entireProcessTree: false);
            }
            catch (ArgumentException)
            {
                return;
            }
            catch (InvalidOperationException)
            {
                return;
            }
        }

        public void Dispose()
        {
        }
    }
}
