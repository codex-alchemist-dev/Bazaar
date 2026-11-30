using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Bazaar.Server.HardwareProbe.Linux;

/// <summary>The real filesystem behind <see cref="IHostFileReader"/>. Reads fail soft: a missing or unreadable path is null or empty.</summary>
public sealed class SystemHostFileReader : IHostFileReader
{
    private const int _maxBytes = 1024 * 1024;

    /// <inheritdoc />
    public async Task<string?> ReadTextAsync(string path, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, useAsync: true);
            var buffer = new byte[_maxBytes];
            var total = 0;
            int read;
            // Pseudo files report length 0, so read to the end with a cap rather than trusting Length.
            while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false)) > 0)
            {
                total += read;
            }

            return Encoding.UTF8.GetString(buffer, 0, total);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <inheritdoc />
    public IReadOnlyList<string> List(string directory)
    {
        try
        {
            return Directory.Exists(directory) ? [.. Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).OfType<string>()] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

/// <summary>
/// Runs a program with <see cref="ProcessStartInfo.ArgumentList"/> (no shell, no string building) and a timeout that kills the process
/// tree (doc 74 section 5.2). A program that is not installed is <see cref="ProcessOutput.Missing"/>.
/// </summary>
public sealed class SystemProcessRunner : IProcessRunner
{
    private const int _maxOutputChars = 256 * 1024;

    /// <inheritdoc />
    public async Task<ProcessOutput> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
    {
        var info = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in arguments)
        {
            info.ArgumentList.Add(a);
        }

        Process? process;
        try
        {
            process = Process.Start(info);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return ProcessOutput.Missing;
        }

        if (process is null)
        {
            return ProcessOutput.Missing;
        }

        using (process)
        {
            process.StandardInput.Close();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            var stdout = process.StandardOutput.ReadToEndAsync(cts.Token);
            var stderr = process.StandardError.ReadToEndAsync(cts.Token);
            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                var text = await stdout.ConfigureAwait(false);
                await stderr.ConfigureAwait(false);
                return new ProcessOutput(true, false, process.ExitCode, text.Length > _maxOutputChars ? text[.._maxOutputChars] : text);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                process.Kill(entireProcessTree: true);
                return new ProcessOutput(true, true, -1, string.Empty);
            }
        }
    }
}
