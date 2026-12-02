using System.Diagnostics;
using System.Text;
using Bazaar.InstalledModules;

namespace Bazaar.ModuleRebuild;

/// <summary>Runs a program and returns its exit code and output. A seam so the producer is tested without a real SDK.</summary>
public interface IProcessRunner
{
    /// <summary>Runs <paramref name="fileName"/> with <paramref name="arguments"/> in <paramref name="workingDirectory"/>.</summary>
    Task<(int ExitCode, string Output)> RunAsync(string fileName, IReadOnlyList<string> arguments, string workingDirectory, CancellationToken ct);
}

/// <summary>The real process runner.</summary>
public sealed class SystemProcessRunner : IProcessRunner
{
    /// <inheritdoc />
    public async Task<(int ExitCode, string Output)> RunAsync(string fileName, IReadOnlyList<string> arguments, string workingDirectory, CancellationToken ct)
    {
        var info = new ProcessStartInfo(fileName) { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in arguments)
        {
            info.ArgumentList.Add(a);
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException("The build program did not start.");
        var output = new StringBuilder();
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        output.Append(await stdout.ConfigureAwait(false)).Append(await stderr.ConfigureAwait(false));
        return (process.ExitCode, output.ToString());
    }
}

/// <summary>Where and how the server is published (settings <c>ModuleRebuild:Build:*</c>).</summary>
public sealed record DotnetPublishOptions(string ProjectPath, string WorkRoot, string Dotnet = "dotnet", string Configuration = "Release", string Version = "0.0.0");

/// <summary>
/// The real <see cref="IServerBuildProducer"/>: publishes the server project with <c>dotnet publish</c> into a work folder, reads every file
/// into the artifact, and adds <c>installed-modules.json</c> rendered for the selection, so the new slot starts with the owner's module set
/// (BAZAAR-COMPONENTS section 3). The install set is a file, not a trimmed distribution, so removing a module from the build itself is a
/// later step; here a removed module is off and its data stays. A selection the install-set rules refuse fails before any build runs.
/// </summary>
public sealed class DotnetPublishProducer(DotnetPublishOptions options, IInstalledModules installed, IProcessRunner runner) : IServerBuildProducer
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
        var (code, log) = await runner.RunAsync(
            options.Dotnet,
            ["publish", options.ProjectPath, "-c", options.Configuration, "-o", output, "--nologo"],
            Path.GetDirectoryName(Path.GetFullPath(options.ProjectPath)) ?? ".",
            ct).ConfigureAwait(false);
        if (code != 0)
        {
            throw new InvalidOperationException($"dotnet publish failed with exit code {code}: {Tail(log)}");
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
