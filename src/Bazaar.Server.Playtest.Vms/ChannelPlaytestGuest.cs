using Bazaar.Server.Playtest.Abstractions;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.Playtest.Vms;

/// <summary>An <see cref="IPlaytestGuest"/> over one open guest channel. Every path is under the project root, which is also the exec working directory.</summary>
public sealed class ChannelPlaytestGuest(IGuestChannel channel, PlaytestVmsSettings settings) : IPlaytestGuest
{
    public async Task<PlaytestGuestExecResult> ExecAsync(
        IReadOnlyList<string> argv, TimeSpan timeout, Func<string, bool> onStdout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(argv);
        ArgumentNullException.ThrowIfNull(onStdout);
        // Returning false from the callback asks the guest to kill the process: cancel a linked token (the channel kills the tree on cancel).
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var result = await channel.ExecAsync(
            new ExecRequest(argv, settings.ProjectRoot, [], timeout),
            chunk =>
            {
                if (chunk.Stream == "stdout" && !onStdout(chunk.Text))
                    stop.Cancel();
                return Task.CompletedTask;
            },
            stop.Token).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return new PlaytestGuestExecResult(result.ExitCode, result.TimedOut);
    }

    public async Task<IReadOnlyList<PlaytestGuestEntry>> ListAsync(string relativeDir, CancellationToken cancellationToken)
    {
        var entries = await channel.ListFilesAsync(relativeDir, cancellationToken).ConfigureAwait(false);
        return [.. entries.Select(e => new PlaytestGuestEntry(e.Name, e.Size, e.IsDirectory))];
    }

    public async Task<Stream> OpenReadAsync(string relativePath, CancellationToken cancellationToken)
    {
        var memory = new MemoryStream();
        try
        {
            await channel.GetFileAsync(settings.ProjectRoot + "/" + relativePath.TrimStart('/'), new CapStream(memory, settings.MaxReadBytes), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await memory.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        memory.Position = 0;
        return memory;
    }

    /// <summary>A write-only stream that refuses to take more than a cap, so a huge guest file cannot exhaust server memory.</summary>
    private sealed class CapStream(Stream inner, long cap) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => inner.Length;

        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (inner.Length + buffer.Length > cap)
                throw new IOException("The guest file is larger than the read cap.");
            inner.Write(buffer);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }
}
