using System.Diagnostics;
using System.Text;
using Bazaar.InstalledModules;

namespace Bazaar.ModuleRebuild;

/// <summary>What one program run produced. <see cref="Output"/> holds only the tail of what the program wrote (stdout and stderr together).</summary>
/// <param name="ExitCode">The exit code, or -1 when the run timed out.</param>
/// <param name="Output">The last part of the output, with a marker when the front was dropped.</param>
/// <param name="TimedOut">The run hit its time limit and the whole process tree was killed.</param>
/// <param name="OutputTruncated">The output was longer than the cap and its front was dropped.</param>
public sealed record ProcessRunResult(int ExitCode, string Output, bool TimedOut = false, bool OutputTruncated = false);

/// <summary>The build program hit its time limit and was killed (a typed failure, so a stuck build is told from a failing one).</summary>
public sealed class BuildTimedOutException(string program, TimeSpan limit, string tail)
    : InvalidOperationException($"{program} timed out after {limit.TotalSeconds:0} s and its process tree was killed: {tail}")
{
    /// <summary>The time limit that was hit.</summary>
    public TimeSpan Limit { get; } = limit;
}

/// <summary>Runs a program and returns its exit code and output. A seam so the producer is tested without a real SDK.</summary>
public interface IProcessRunner
{
    /// <summary>Runs <paramref name="fileName"/> with <paramref name="arguments"/> in <paramref name="workingDirectory"/>, for at most <paramref name="timeout"/>. A run that passes the limit is killed with its children and reported as timed out; cancelling <paramref name="ct"/> kills it too and throws.</summary>
    Task<ProcessRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan timeout, CancellationToken ct);
}

/// <summary>The real process runner: no shell, a time limit, the process tree killed on timeout or cancel, and only the output tail kept.</summary>
/// <param name="outputMaxKib">How much of the output tail is kept, in KiB (characters, in effect).</param>
public sealed class SystemProcessRunner(int outputMaxKib = SystemProcessRunner.DefaultOutputMaxKib) : IProcessRunner
{
    /// <summary>The default output cap: 256 KiB, enough for the end of a compiler log.</summary>
    public const int DefaultOutputMaxKib = 256;

    /// <summary>Put in front of an output that lost its beginning.</summary>
    public const string TruncationMarker = "[output truncated: earlier lines dropped]\n";

    private static readonly TimeSpan _killGrace = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public async Task<ProcessRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan timeout, CancellationToken ct)
    {
        var info = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in arguments)
        {
            info.ArgumentList.Add(a);
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException("The build program did not start.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var tail = new TailBuffer(Math.Max(1, outputMaxKib) * 1024);
        var pumps = Task.WhenAll(tail.PumpAsync(process.StandardOutput), tail.PumpAsync(process.StandardError));
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            await pumps.WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelled or past the limit: either way no child may outlive this call.
            await KillTreeAsync(process, pumps).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            return new ProcessRunResult(-1, tail.ToString(), TimedOut: true, OutputTruncated: tail.Truncated);
        }

        return new ProcessRunResult(process.ExitCode, tail.ToString(), OutputTruncated: tail.Truncated);
    }

    private static async Task KillTreeAsync(Process process, Task pumps)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Exited between the check and the kill.
        }

        try
        {
            await process.WaitForExitAsync().WaitAsync(_killGrace).ConfigureAwait(false);
            await pumps.WaitAsync(_killGrace).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or ObjectDisposedException)
        {
            // A pipe held by something outside the tree: give up on the text, the process is gone.
        }
    }

    /// <summary>Keeps the last <c>cap</c> characters of what is pumped into it (a build's error is at its end), draining the rest.</summary>
    private sealed class TailBuffer(int cap)
    {
        private readonly StringBuilder _text = new();
        private readonly Lock _gate = new();

        public bool Truncated { get; private set; }

        public async Task PumpAsync(StreamReader reader)
        {
            var buffer = new char[4096];
            try
            {
                int n;
                while ((n = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
                {
                    lock (_gate)
                    {
                        _text.Append(buffer, 0, n);
                        if (_text.Length > cap)
                        {
                            _text.Remove(0, _text.Length - cap);
                            Truncated = true;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The pipe closed under the read (the process was killed).
            }
        }

        public override string ToString()
        {
            lock (_gate)
            {
                return Truncated ? TruncationMarker + _text : _text.ToString();
            }
        }
    }
}

/// <summary>Where and how the server is published (settings <c>ModuleRebuild:Build:*</c>).</summary>
/// <param name="ProjectPath">The server project to publish.</param>
/// <param name="WorkRoot">The folder builds are written under.</param>
/// <param name="Dotnet">The dotnet program.</param>
/// <param name="Configuration">The build configuration.</param>
/// <param name="Version">The version recorded in the artifact.</param>
/// <param name="Timeout">The time limit of the publish (<c>ModuleRebuild:Build:Timeout</c>); the process tree is killed at the limit.</param>
public sealed record DotnetPublishOptions(string ProjectPath, string WorkRoot, string Dotnet = "dotnet", string Configuration = "Release", string Version = "0.0.0", TimeSpan? Timeout = null)
{
    /// <summary>The default time limit of one publish: 30 minutes.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(30);
}

/// <summary>
/// Renders the server's distribution manifest (the list of modules a build ships) for a module selection, so a module the owner uninstalled is
/// not in the new build at all. A seam: the implementation loads the shipped manifest, which the producer does not.
/// </summary>
public interface IServerDistributionTrimmer
{
    /// <summary>The distribution manifest JSON for <paramref name="selectedModuleIds"/>.</summary>
    /// <exception cref="InvalidOperationException">The trim would leave a shipped module without a hard dependency; nothing is built.</exception>
    string Trim(IReadOnlyCollection<string> selectedModuleIds);
}

/// <summary>
/// The real <see cref="IServerBuildProducer"/>: publishes the server project with <c>dotnet publish</c> into a work folder, reads every file
/// into the artifact, and adds <c>installed-modules.json</c> rendered for the selection, so the new slot starts with the owner's module set
/// (BAZAAR-COMPONENTS section 3). With a trimmer, the build also embeds a distribution manifest without the uninstalled modules (MSBuild property
/// <c>BazaarDistributionFile</c>), so they are not loaded, have no manifest entry and no routes or hosted services; their data stays. Without one a
/// removed module is only off. A selection the install-set rules refuse fails before any build runs.
/// </summary>
public sealed class DotnetPublishProducer(DotnetPublishOptions options, IInstalledModules installed, IProcessRunner runner, IServerDistributionTrimmer? trimmer = null) : IServerBuildProducer
{
    /// <summary>The file name the install set is carried in, inside the slot.</summary>
    public const string InstalledModulesFileName = "installed-modules.json";

    /// <inheritdoc />
    public async Task<ServerBuildArtifact> BuildAsync(RebuildRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var rendered = installed.RenderSelection(request.SelectedModuleIds, out var problems)
                       ?? throw new InvalidOperationException("The selection is invalid: " + string.Join(", ", problems));
        if (request.BuildId.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
        {
            throw new ArgumentException("The build id may hold only letters, digits, '-' and '_'.", nameof(request));
        }

        var output = Path.Combine(options.WorkRoot, request.BuildId);
        if (Directory.Exists(output))
        {
            Directory.Delete(output, recursive: true);
        }

        Directory.CreateDirectory(output);
        var arguments = new List<string> { "publish", options.ProjectPath, "-c", options.Configuration, "-o", output, "--nologo" };
        if (trimmer is not null)
        {
            // Kept beside the output folder, never inside it, so it is not part of the artifact.
            var trimmedDirectory = Path.Combine(options.WorkRoot, ".distribution");
            Directory.CreateDirectory(trimmedDirectory);
            var trimmedFile = Path.Combine(trimmedDirectory, request.BuildId + ".json");
            await File.WriteAllTextAsync(trimmedFile, trimmer.Trim(request.SelectedModuleIds), ct).ConfigureAwait(false);
            arguments.Add("-p:BazaarDistributionFile=" + trimmedFile);
        }

        var limit = options.Timeout is { } t && t > TimeSpan.Zero ? t : DotnetPublishOptions.DefaultTimeout;
        var result = await runner.RunAsync(
            options.Dotnet,
            arguments,
            Path.GetDirectoryName(Path.GetFullPath(options.ProjectPath)) ?? ".",
            limit,
            ct).ConfigureAwait(false);
        if (result.TimedOut)
        {
            throw new BuildTimedOutException("dotnet publish", limit, Tail(result.Output));
        }

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"dotnet publish failed with exit code {result.ExitCode}: {Tail(result.Output)}");
        }

        var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(output, path).Replace(Path.DirectorySeparatorChar, '/');
            files[relative] = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        }

        files[InstalledModulesFileName] = Encoding.UTF8.GetBytes(rendered);
        return new ServerBuildArtifact(options.Version, request.BuildId, files);
    }

    private static string Tail(string text) => text.Length <= 400 ? text : text[^400..];
}
