namespace Bazaar.Server.WhatIf.Host;

/// <summary>
/// <see cref="ISandboxPushGate"/> that commits the sandbox's work, bundles it in the guest, reads the bundle through the channel and hands it to
/// <see cref="ISandboxRefPusher"/> on the host (docs/design/26 section 3, "What If sandbox flow"; DECISIONS-LOG C05). No token and no ref
/// credential enters the VM. The ref must be under <c>sandbox/</c> and is checked again here, not only by the runner.
/// </summary>
public sealed class GuestBundlePushGate : ISandboxPushGate
{
    private readonly SandboxSessionRegistry _sessions;
    private readonly ISandboxRefPusher _pusher;
    private readonly WhatIfHostSettings _settings;

    internal GuestBundlePushGate(SandboxSessionRegistry sessions, ISandboxRefPusher pusher, WhatIfHostSettings settings)
    {
        _sessions = sessions;
        _pusher = pusher;
        _settings = settings.Validated();
    }

    public async Task<string> PushAsync(SandboxPushRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!SandboxRequestGuard.IsSandboxRef(request.Ref))
            throw new InvalidOperationException("Only sandbox/ refs may be pushed.");
        var session = _sessions.Find(request.SessionId) ?? throw new InvalidOperationException("The sandbox session is not live.");

        const string bundlePath = ".git/bazaar-whatif.bundle";
        var channel = session.Channel;
        await RunAsync(["git", "add", "-A"], ct).ConfigureAwait(false);
        await RunAsync(["git", "-c", "user.name=bazaar-sandbox", "-c", "user.email=sandbox@invalid", "commit", "--allow-empty", "-q", "-m", $"sandbox {request.Branch}"], ct).ConfigureAwait(false);
        await RunAsync(["git", "bundle", "create", bundlePath, "HEAD", "^" + session.BaseCommit], ct).ConfigureAwait(false);

        await using var bundle = new MemoryStream();
        await channel.GetFileAsync(_settings.RepoPath + "/" + bundlePath, new CappedWriteStream(bundle, _settings.BundleMaxBytes), ct).ConfigureAwait(false);
        bundle.Position = 0;
        return await _pusher.PushBundleAsync(request.Ref, bundle, ct).ConfigureAwait(false);

        async Task RunAsync(string[] argv, CancellationToken token)
        {
            var output = await GuestCommands.RunAsync(channel, _settings.RepoPath, argv, _settings.GitTimeout, _settings.MaxOutputChars, token).ConfigureAwait(false);
            if (!output.Succeeded)
                throw new InvalidOperationException("A git command failed in the sandbox guest.");
        }
    }
}

/// <summary>A write-only stream that refuses to take more than a cap, so a huge guest file cannot exhaust server memory.</summary>
internal sealed class CappedWriteStream(Stream inner, long cap) : Stream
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
