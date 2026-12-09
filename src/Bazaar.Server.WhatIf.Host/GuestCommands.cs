using System.Text;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.WhatIf.Host;

/// <summary>Runs one command in a sandbox guest and keeps a capped copy of its stdout.</summary>
internal static class GuestCommands
{
    public sealed record Output(ExecResult Result, string Stdout)
    {
        public bool Succeeded => Result.Succeeded;
    }

    public static async Task<Output> RunAsync(IGuestChannel channel, string cwd, IReadOnlyList<string> argv, TimeSpan timeout, int maxChars, CancellationToken ct)
    {
        var stdout = new StringBuilder();
        var result = await channel.ExecAsync(
            new ExecRequest(argv, cwd, [], timeout),
            chunk =>
            {
                if (chunk.Stream == "stdout" && stdout.Length < maxChars)
                    stdout.Append(chunk.Text, 0, Math.Min(chunk.Text.Length, maxChars - stdout.Length));
                return Task.CompletedTask;
            },
            ct).ConfigureAwait(false);
        return new Output(result, stdout.ToString());
    }
}
