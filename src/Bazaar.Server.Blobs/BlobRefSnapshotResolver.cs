using System.Buffers;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Refs;
using Cdax.Blob;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Blobs;

/// <summary>
/// Makes the snapshot of a <c>blob</c> attachment for a person's <c>gc.send</c> (doc 01 "Posting attachments and references", PROPOSED):
/// <c>{"mediaType","size"}</c>, both taken from the blob store. The client's media type is a hint and is never read. The poster must be the
/// uploader or otherwise be allowed to read the blob (<see cref="IBlobReadAccess"/>), else the answer is null and the send is refused.
/// </summary>
/// <remarks>
/// The store and the access check are resolved on first use, so a host that registers blobs without a store still builds the GC send handler.
/// The resolver is told only the poster's id, so the read check runs as a <see cref="PrincipalKind.Human"/>: the uploader rule (the usual
/// case) does not depend on the kind, and a non-uploader is judged by the ordinary member grant.
/// </remarks>
public sealed class BlobRefSnapshotResolver(IServiceProvider services) : IEntryRefSnapshotResolver
{
    /// <summary>How many leading bytes are looked at to name the media type.</summary>
    public const int SniffBytes = 8192;

    /// <inheritdoc />
    public string Kind => "blob";

    /// <inheritdoc />
    public ValueTask<string?> ResolveAsync(string id, Guid posterId, string? mediaTypeHint, CancellationToken ct) =>
        ResolveAsync(id, posterId, mediaTypeHint, null, ct);

    /// <inheritdoc />
    public async ValueTask<string?> ResolveAsync(string id, Guid posterId, string? mediaTypeHint, string? nameHint, CancellationToken ct)
    {
        if (!BlobIds.TryNormalizeHash(id, out var hash))
            return null;
        var access = services.GetRequiredService<IBlobReadAccess>();
        if (!await access.CanReadAsync(hash, new GcPrincipal(posterId, PrincipalKind.Human, string.Empty), ct).ConfigureAwait(false))
            return null;

        var blob = await services.GetRequiredService<IBlobStore>().OpenAsync(hash, ct).ConfigureAwait(false);
        if (blob is null)
            return null;
        await using (blob.Content.ConfigureAwait(false))
        {
            var buffer = new byte[(int)Math.Min(SniffBytes, Math.Max(blob.Length, 0))];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = await blob.Content.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
                if (n == 0)
                    break;
                read += n;
            }

            var mediaType = Sniff(buffer.AsSpan(0, read), complete: blob.Length <= read);
            var snapshot = new JsonObject { ["mediaType"] = mediaType, ["size"] = blob.Length };
            if (CleanName(nameHint) is { } name)
                snapshot["name"] = name;
            return snapshot.ToJsonString();
        }
    }

    /// <summary>Longest file name kept.</summary>
    public const int MaxNameChars = 120;

    /// <summary>
    /// The client's file name as a display label: any path cut off (up to the last <c>/</c> or <c>\</c>), control characters dropped, trimmed and
    /// cut to <see cref="MaxNameChars"/>. Null when nothing is left. Never used as a path or to pick the media type.
    /// </summary>
    public static string? CleanName(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return null;
        var cut = raw.AsSpan(raw.AsSpan().LastIndexOfAny('/', '\\') + 1);
        var sb = new System.Text.StringBuilder(cut.Length);
        foreach (var c in cut)
        {
            if (!char.IsControl(c))
                sb.Append(c);
        }

        var name = sb.ToString().Trim();
        if (name.Length > MaxNameChars)
            name = name[..MaxNameChars];
        return name.Length == 0 ? null : name;
    }

    /// <summary>
    /// Names the media type from the leading bytes: PNG, JPEG, GIF, WebP and PDF by signature; valid UTF-8 with no NUL as <c>text/plain</c>;
    /// anything else <c>application/octet-stream</c>. <paramref name="complete"/> is false when the span is only the start of a longer blob,
    /// so a character cut at the end is not counted against it.
    /// </summary>
    public static string Sniff(ReadOnlySpan<byte> head, bool complete)
    {
        if (head.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            return "image/png";
        if (head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
            return "image/jpeg";
        if (head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8))
            return "image/gif";
        if (head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head.Slice(8, 4).SequenceEqual("WEBP"u8))
            return "image/webp";
        if (head.StartsWith("%PDF-"u8))
            return "application/pdf";
        if (head.Length > 0 && head.IndexOf((byte)0) < 0 && IsUtf8(head, complete))
            return "text/plain";
        return "application/octet-stream";
    }

    private static bool IsUtf8(ReadOnlySpan<byte> bytes, bool complete)
    {
        var chars = new char[bytes.Length];
        var status = Utf8.ToUtf16(bytes, chars, out _, out _, replaceInvalidSequences: false, isFinalBlock: complete);
        return status is OperationStatus.Done or OperationStatus.NeedMoreData;
    }
}
