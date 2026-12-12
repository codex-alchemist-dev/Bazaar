using System.ComponentModel;
using System.Diagnostics;

namespace Bazaar.DeviceApproval.Linux;

/// <summary>The result of one <c>tpm2-tools</c> run.</summary>
public sealed record TpmToolResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>Runs one <c>tpm2-tools</c> program with an argument list (no shell). A fake stands in for it in unit tests.</summary>
public interface ITpmToolRunner
{
    /// <summary>Runs <paramref name="tool"/> (for example <c>tpm2_sign</c>). Throws <see cref="FileNotFoundException"/> when the program is not installed.</summary>
    Task<TpmToolResult> RunAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

/// <summary>Where the TPM is and where its tools are. Defaults follow <c>tpm2-tools</c>: the kernel resource manager at <c>/dev/tpmrm0</c>.</summary>
/// <param name="Handle">The persistent handle of the approval key, as hex text (default <c>0x81010B2A</c>).</param>
/// <param name="Tcti">The <c>TPM2TOOLS_TCTI</c> value; null leaves the tools' own default.</param>
/// <param name="ToolDirectory">Directory holding the tools; null searches <c>PATH</c>.</param>
/// <param name="Timeout">How long one tool may run.</param>
public sealed record TpmApprovalOptions(string Handle = TpmApprovalOptions.DefaultHandle, string? Tcti = null, string? ToolDirectory = null, TimeSpan? Timeout = null)
{
    /// <summary>The shipped handle of the owner-approval key (doc 32 section 5a.2).</summary>
    public const string DefaultHandle = "0x81010B2A";

    /// <summary>True for a persistent handle as ten characters: <c>0x</c> and eight hex digits. Anything else must never reach a tool argument.</summary>
    public static bool IsValidHandle(string? handle) =>
        handle is { Length: 10 } && handle.StartsWith("0x", StringComparison.Ordinal) && handle.AsSpan(2).IndexOfAnyExceptInRange('0', '9') is var i
        && (i < 0 || handle.AsSpan(2).ToString().All(Uri.IsHexDigit));

    /// <summary>The per-tool time limit, 20 seconds when unset.</summary>
    public TimeSpan EffectiveTimeout => Timeout ?? TimeSpan.FromSeconds(20);
}

/// <summary>Runs the real tools as child processes.</summary>
public sealed class SystemTpmToolRunner(TpmApprovalOptions options) : ITpmToolRunner
{
    /// <inheritdoc />
    public async Task<TpmToolResult> RunAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tool);
        ArgumentNullException.ThrowIfNull(arguments);
        var fileName = options.ToolDirectory is { Length: > 0 } dir ? Path.Combine(dir, tool) : tool;
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        if (options.Tcti is { Length: > 0 } tcti)
        {
            info.Environment["TPM2TOOLS_TCTI"] = tcti;
        }

        using var process = new Process { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (Win32Exception e)
        {
            throw new FileNotFoundException($"Could not start '{tool}': {e.Message}", fileName, e);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.EffectiveTimeout);
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return new TpmToolResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"'{tool}' did not finish within {options.EffectiveTimeout}.");
        }
    }
}
