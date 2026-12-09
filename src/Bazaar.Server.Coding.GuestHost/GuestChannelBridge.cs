using CodingChannel = Bazaar.Server.Coding.Workspace.IGuestChannel;
using CodingExecRequest = Bazaar.Server.Coding.Workspace.ExecRequest;
using CodingExecResult = Bazaar.Server.Coding.Workspace.ExecResult;
using CodingOutputChunk = Bazaar.Server.Coding.Workspace.OutputChunk;
using WireChannel = Bazaar.Server.VmTransport.IGuestChannel;
using WireExecRequest = Bazaar.Server.VmTransport.ExecRequest;

namespace Bazaar.Server.Coding.GuestHost;

/// <summary>
/// The coding harness's provisional guest channel (<see cref="CodingChannel"/>) over doc 16's guest wire (<see cref="WireChannel"/>). The
/// wire carries environment variable names only, never values, so a request that has an environment is refused instead of being sent with
/// the values dropped (the transport's own note on its <c>ExecRequest</c>). The harness never sets one: the guest's own environment applies.
/// </summary>
public sealed class GuestChannelBridge(WireChannel wire) : CodingChannel
{
    private readonly WireChannel _wire = wire ?? throw new ArgumentNullException(nameof(wire));

    /// <inheritdoc />
    /// <exception cref="ArgumentException">The request carries environment values, which the guest wire cannot send.</exception>
    public async Task<CodingExecResult> ExecAsync(CodingExecRequest req, Func<CodingOutputChunk, Task> onOutput, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        ArgumentNullException.ThrowIfNull(onOutput);
        if (req.Env.Count > 0)
        {
            throw new ArgumentException("The guest wire sends no environment values; the request must carry none.", nameof(req));
        }

        var result = await _wire.ExecAsync(
            new WireExecRequest(req.Argv, req.Cwd, [], req.Timeout),
            chunk => onOutput(new CodingOutputChunk(chunk.Seq, chunk.Stream, chunk.Text)),
            ct).ConfigureAwait(false);
        return new CodingExecResult(result.ExitCode, result.TimedOut, result.Cancelled);
    }

    /// <inheritdoc />
    public Task PutFileAsync(string guestPath, Stream content, string sha256, CancellationToken ct) =>
        _wire.PutFileAsync(guestPath, content, sha256, ct);

    /// <inheritdoc />
    public Task GetFileAsync(string guestPath, Stream sink, CancellationToken ct) =>
        _wire.GetFileAsync(guestPath, sink, ct);
}
