using Bazaar.Server.VmTransport;

namespace Bazaar.Server.Coding.GuestHost;

/// <summary>
/// Makes the guest wire's worktree-relative file calls (delete, list, resolve real path) mean "relative to this worktree" when the guest agent's
/// first allowed root is the workspace mount, not one worktree (doc 17, "Guest worktree root": one mount, many worktrees under it). The wire
/// takes those paths relative to the guest's first root (doc 16, workspace file operations); this wrapper prefixes the worktree's path under the
/// mount, and removes the prefix from a resolved path. A resolved path outside the worktree reads as null (fail closed). The guest still refuses
/// absolute paths and <c>..</c> in what it receives. Calls that take absolute guest paths pass through unchanged.
/// </summary>
public sealed class MountRelativeGuestChannel(IGuestChannel inner, string worktreeUnderMount) : IGuestChannel
{
    private readonly IGuestChannel _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly string _prefix = string.IsNullOrWhiteSpace(worktreeUnderMount) ? throw new ArgumentException("A path is required.", nameof(worktreeUnderMount)) : worktreeUnderMount.Trim('/');

    /// <inheritdoc />
    public Task<ExecResult> ExecAsync(ExecRequest req, Func<OutputChunk, Task> onOutput, CancellationToken ct) => _inner.ExecAsync(req, onOutput, ct);

    /// <inheritdoc />
    public Task PutFileAsync(string guestPath, Stream content, string sha256, CancellationToken ct) => _inner.PutFileAsync(guestPath, content, sha256, ct);

    /// <inheritdoc />
    public Task GetFileAsync(string guestPath, Stream sink, CancellationToken ct) => _inner.GetFileAsync(guestPath, sink, ct);

    /// <inheritdoc />
    public Task DeleteFileAsync(string relativePath, CancellationToken ct) => _inner.DeleteFileAsync(Prefixed(relativePath), ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<GuestDirectoryEntry>> ListFilesAsync(string relativeDir, CancellationToken ct) => _inner.ListFilesAsync(Prefixed(relativeDir), ct);

    /// <inheritdoc />
    public async Task<string?> ResolveRealPathAsync(string relativePath, CancellationToken ct)
    {
        var real = await _inner.ResolveRealPathAsync(Prefixed(relativePath), ct).ConfigureAwait(false);
        if (real is null)
        {
            return null;
        }

        if (real == _prefix)
        {
            return ".";
        }

        return real.StartsWith(_prefix + "/", StringComparison.Ordinal) ? real[(_prefix.Length + 1)..] : null;
    }

    /// <inheritdoc />
    public Task<GuestTreePage> ListTreeAsync(string guestDirectory, string after, CancellationToken ct) => _inner.ListTreeAsync(guestDirectory, after, ct);

    /// <inheritdoc />
    public Task DeleteTreeAsync(string guestDirectory, CancellationToken ct) => _inner.DeleteTreeAsync(guestDirectory, ct);

    /// <inheritdoc />
    public Task<IGuestPty> OpenPtyAsync(int cols, int rows, CancellationToken ct) => _inner.OpenPtyAsync(cols, rows, ct);

    private string Prefixed(string relative) => relative is "" or "." ? _prefix : _prefix + "/" + relative;
}
