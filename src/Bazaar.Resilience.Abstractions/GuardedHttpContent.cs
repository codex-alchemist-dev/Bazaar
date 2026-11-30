using System.Net;
using Bazaar.Resilience;

namespace Bazaar.Resilience;

/// <summary>
/// Wraps a response body so a quiet upstream ends the read (idle timeout) and the client's concurrency slot is given back as soon as
/// the body is finished, closed or has failed, whichever comes first.
/// </summary>
internal sealed class GuardedHttpContent : HttpContent
{
    private readonly HttpContent _inner;
    private readonly string _client;
    private readonly TimeSpan _idle;
    private readonly TimeProvider _time;
    private readonly Action _release;
    private int _released;

    public GuardedHttpContent(HttpContent inner, string client, TimeSpan idle, TimeProvider time, Action release)
    {
        _inner = inner;
        _client = client;
        _idle = idle;
        _time = time;
        _release = release;
        foreach (var h in inner.Headers)
        {
            Headers.TryAddWithoutValidation(h.Key, h.Value);
        }
    }

    internal void Release()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0)
        {
            _release();
        }
    }

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        await SerializeToStreamAsync(stream, context, CancellationToken.None).ConfigureAwait(false);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        try
        {
            await using var source = await CreateContentReadStreamAsync(cancellationToken).ConfigureAwait(false);
            await source.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Release();
        }
    }

    protected override Task<Stream> CreateContentReadStreamAsync() => CreateContentReadStreamAsync(CancellationToken.None);

    protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
    {
        try
        {
            var raw = await _inner.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return new IdleStream(raw, _client, _idle, _time, Release);
        }
        catch
        {
            Release();
            throw;
        }
    }

    protected override bool TryComputeLength(out long length)
    {
        length = _inner.Headers.ContentLength ?? 0;
        return _inner.Headers.ContentLength.HasValue;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
            Release();
        }

        base.Dispose(disposing);
    }

    private sealed class IdleStream : Stream
    {
        private readonly Stream _raw;
        private readonly string _client;
        private readonly TimeSpan _idle;
        private readonly TimeProvider _time;
        private readonly Action _release;

        public IdleStream(Stream raw, string client, TimeSpan idle, TimeProvider time, Action release)
        {
            _raw = raw;
            _client = client;
            _idle = idle;
            _time = time;
            _release = release;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            CancellationTokenSource? idleCts = null;
            CancellationTokenSource? linked = null;
            try
            {
                var token = cancellationToken;
                if (_idle > TimeSpan.Zero)
                {
                    idleCts = new CancellationTokenSource(_idle, _time);
                    linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, idleCts.Token);
                    token = linked.Token;
                }

                var n = await _raw.ReadAsync(buffer, token).ConfigureAwait(false);
                if (n == 0)
                {
                    _release();
                }

                return n;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && idleCts is { IsCancellationRequested: true })
            {
                _release();
                throw new HttpResilienceException(
                    HttpResilienceFailure.Idle, _client, $"The response from '{_client}' went quiet for {_idle.TotalSeconds:0.#} s.");
            }
            catch
            {
                _release();
                throw;
            }
            finally
            {
                linked?.Dispose();
                idleCts?.Dispose();
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => _raw.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => _raw.Read(buffer);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _raw.Dispose();
                _release();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await _raw.DisposeAsync().ConfigureAwait(false);
            _release();
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
