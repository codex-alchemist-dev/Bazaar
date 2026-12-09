using System.Diagnostics;

namespace Bazaar.Server.VmImageBuild;

/// <summary>One program command. The arguments are an array, never shell text. <paramref name="Environment"/> adds to the inherited environment.</summary>
public sealed record ImageToolCall(string Program, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string>? Environment = null);

/// <summary>What a program printed and how it ended. <see cref="Started"/> false means the program could not be started (not installed).</summary>
public sealed record ImageToolResult(bool Started, int ExitCode, string StandardOutput, string StandardError);

/// <summary>Runs the external programs of an image build (qemu-img, virt-customize, virt-cat). The seam keeps the builder testable without them.</summary>
public interface IImageToolRunner
{
    /// <summary>Runs one program with a time limit. A timeout kills the process tree and throws <see cref="TimeoutException"/>; cancellation propagates.</summary>
    Task<ImageToolResult> RunAsync(ImageToolCall command, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>Runs programs as child processes with no shell. Output is read in full (the programs used here print little).</summary>
public sealed class ProcessImageToolRunner : IImageToolRunner
{
    /// <inheritdoc />
    public async Task<ImageToolResult> RunAsync(ImageToolCall command, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var info = new ProcessStartInfo(command.Program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in command.Arguments)
        {
            info.ArgumentList.Add(argument);
        }

        if (command.Environment is not null)
        {
            foreach (var (key, value) in command.Environment)
            {
                info.Environment[key] = value;
            }
        }

        Process process;
        try
        {
            process = Process.Start(info) ?? throw new InvalidOperationException("The process did not start.");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new ImageToolResult(false, -1, string.Empty, string.Empty);
        }

        using (process)
        {
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException($"{Path.GetFileName(command.Program)} did not finish within {timeout.TotalSeconds:0} seconds.");
            }

            return new ImageToolResult(true, process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
    }
}
