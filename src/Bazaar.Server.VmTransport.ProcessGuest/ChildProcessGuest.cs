using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.VmTransport.ProcessGuest;

/// <summary>A started guest agent child process. Disposing kills its process tree.</summary>
public sealed partial class ChildProcessGuest : IRunningGuestProcess
{
    private readonly Process _process;
    private readonly Task _stderr;

    private ChildProcessGuest(Process process, ILogger logger)
    {
        _process = process;
        Stream = new DuplexStream(process.StandardOutput.BaseStream, process.StandardInput.BaseStream);
        Exited = process.WaitForExitAsync(CancellationToken.None);
        _stderr = Task.Run(async () =>
        {
            try
            {
                string? line;
                while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) is not null)
                {
                    LogAgentLine(logger, line);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The process ended.
            }
        });
    }

    /// <inheritdoc />
    public Stream Stream { get; }

    /// <inheritdoc />
    public Task Exited { get; }

    /// <summary>Starts <paramref name="info"/>, which must redirect stdin, stdout and stderr.</summary>
    public static ChildProcessGuest Start(ProcessStartInfo info, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(logger);
        var process = Process.Start(info) ?? throw new InvalidOperationException("The guest agent process did not start.");
        return new ChildProcessGuest(process, logger);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }

        await WaitQuietlyAsync(Exited, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await WaitQuietlyAsync(_stderr, TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        _process.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "guest agent: {Line}")]
    private static partial void LogAgentLine(ILogger logger, string line);

    private static async Task WaitQuietlyAsync(Task task, TimeSpan timeout)
    {
        try
        {
            await task.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Left to the process exit; the caller disposes the process next.
        }
    }

    private sealed class DuplexStream(Stream read, Stream write) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => write.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => write.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => read.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => read.ReadAsync(buffer, cancellationToken);

        public override void Write(byte[] buffer, int offset, int count) => write.Write(buffer, offset, count);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => write.WriteAsync(buffer, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                read.Dispose();
                write.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
