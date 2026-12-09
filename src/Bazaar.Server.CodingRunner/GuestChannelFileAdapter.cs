using Bazaar.Server.CodingEdit;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.CodingRunner;

/// <summary>
/// Binds the edit module's <see cref="IGuestFileChannel"/> to the guest wire (doc 16, <see cref="IGuestChannel"/> of the transport). The
/// edit module speaks absolute guest paths; the wire speaks paths relative to the worktree root, so this adapter converts between them
/// and refuses any absolute path outside <paramref name="guestRoot"/>. A missing file reads as null, so a new file can be created.
/// </summary>
/// <remarks>
/// The guest reports a missing file as a <see cref="GuestFileException"/>, which carries only its message, so the message is matched on
/// "not found" and "no such file". Any other refusal still propagates, and the edit fails closed rather than reading as absent.
/// </remarks>
public sealed class GuestChannelFileAdapter : IGuestFileChannel
{
    private readonly IGuestChannel _wire;
    private readonly string _root;

    /// <summary>Creates the adapter over one guest's wire, for the worktree rooted at <paramref name="guestRoot"/> in the guest.</summary>
    public GuestChannelFileAdapter(IGuestChannel wire, string guestRoot)
    {
        ArgumentNullException.ThrowIfNull(wire);
        ArgumentException.ThrowIfNullOrWhiteSpace(guestRoot);
        _wire = wire;
        _root = guestRoot.TrimEnd('/');
    }

    /// <inheritdoc />
    public async Task<byte[]?> GetFileAsync(string guestPath, CancellationToken ct)
    {
        using var sink = new MemoryStream();
        try
        {
            await _wire.GetFileAsync(guestPath, sink, ct).ConfigureAwait(false);
        }
        catch (GuestFileException ex) when (IsMissing(ex))
        {
            return null;
        }

        return sink.ToArray();
    }

    /// <inheritdoc />
    public async Task PutFileAsync(string guestPath, byte[] content, string sha256, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var source = new MemoryStream(content, writable: false);
        await _wire.PutFileAsync(guestPath, source, sha256, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task DeleteFileAsync(string guestPath, CancellationToken ct) =>
        _wire.DeleteFileAsync(RelativeOf(guestPath), ct);

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ListFilesAsync(string guestDirectory, CancellationToken ct)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(guestDirectory);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            var relative = RelativeOf(directory);
            // The wire takes an empty path for the worktree root itself.
            var entries = await _wire.ListFilesAsync(relative == "." ? string.Empty : relative, ct).ConfigureAwait(false);
            foreach (var entry in entries)
            {
                var child = AbsoluteOf(relative == "." ? entry.Name : $"{relative}/{entry.Name}");
                if (entry.IsDirectory)
                {
                    pending.Push(child);
                }
                else
                {
                    files.Add(child);
                }
            }
        }

        files.Sort(StringComparer.Ordinal);
        return files;
    }

    /// <inheritdoc />
    public async Task<string?> ResolveRealPathAsync(string guestPath, CancellationToken ct)
    {
        var real = await _wire.ResolveRealPathAsync(RelativeOf(guestPath), ct).ConfigureAwait(false);
        return real is null ? null : AbsoluteOf(real);
    }

    private static bool IsMissing(GuestFileException ex) =>
        ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("is missing", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("no such file", StringComparison.OrdinalIgnoreCase);

    // Returns the path relative to the worktree root, or "." for the root. A path outside the root is refused.
    private string RelativeOf(string guestPath)
    {
        if (guestPath == _root)
        {
            return ".";
        }

        if (guestPath.StartsWith(_root + "/", StringComparison.Ordinal))
        {
            return guestPath[(_root.Length + 1)..];
        }

        throw new ArgumentException("The guest path is outside the worktree root.", nameof(guestPath));
    }

    private string AbsoluteOf(string relative) => relative == "." ? _root : $"{_root}/{relative}";
}
