using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Bazaar.Client.Chat.Attachments;

/// <summary>
/// Blob upload and download over the resumable HTTP surface (doc 02): <c>POST /blobs</c> opens an upload (<c>Upload-Length</c>,
/// <c>Upload-Sha256</c>), <c>PATCH /blobs/uploads/{id}</c> appends chunks at <c>Upload-Offset</c>, <c>HEAD</c> reports where the server is
/// after a dropped chunk, and <c>GET /blobs/{hash}</c> reads a blob the viewer may see. The bearer is read on each request.
/// </summary>
/// <param name="http">Client whose base address is the server origin.</param>
/// <param name="credential">The device bearer token, read per request; null sends none.</param>
/// <param name="chunkBytes">Bytes per PATCH.</param>
public sealed class HttpChatBlobTransfer(HttpClient http, Func<string?> credential, int chunkBytes = 1024 * 1024) : IChatBlobTransfer
{
    private const int _maxAttempts = 4;
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <inheritdoc />
    public async Task<string> UploadAsync(ReadOnlyMemory<byte> content, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        if (content.Length < 1) throw new ChatAttachmentException("The file is empty.");
        string hash = Convert.ToHexStringLower(SHA256.HashData(content.Span));
        long total = content.Length;

        string id;
        using (var open = Request(HttpMethod.Post, "blobs"))
        {
            open.Headers.TryAddWithoutValidation("Upload-Length", total.ToString(CultureInfo.InvariantCulture));
            open.Headers.TryAddWithoutValidation("Upload-Sha256", hash);
            using var response = await _http.SendAsync(open, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.Created) throw Refused(response.StatusCode);
            id = ReadString(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false), "upload_id")
                ?? throw new ChatAttachmentException("The server's upload answer was not understood.");
        }

        long offset = 0;
        int failures = 0;
        progress?.Report(0);
        while (true)
        {
            int length = (int)Math.Min(chunkBytes, total - offset);
            using var patch = Request(HttpMethod.Patch, $"blobs/uploads/{Uri.EscapeDataString(id)}");
            patch.Headers.TryAddWithoutValidation("Upload-Offset", offset.ToString(CultureInfo.InvariantCulture));
            patch.Content = new ByteArrayContent(content.Slice((int)offset, length).ToArray());
            HttpResponseMessage? response = null;
            try
            {
                response = await _http.SendAsync(patch, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                // A dropped connection: ask where the server is and go on from there.
            }

            using (response)
            {
                if (response?.StatusCode == HttpStatusCode.NoContent)
                {
                    offset += length;
                    failures = 0;
                    progress?.Report(offset);
                    if (offset >= total) throw new ChatAttachmentException("The server did not finish the upload.");
                    continue;
                }

                if (response?.StatusCode == HttpStatusCode.OK)
                {
                    string? stored = ReadString(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false), "hash");
                    if (!string.Equals(stored, hash, StringComparison.OrdinalIgnoreCase)) throw new ChatAttachmentException("The stored file does not match what was sent.");
                    progress?.Report(total);
                    return hash;
                }

                if (response is not null && response.StatusCode != HttpStatusCode.Conflict && (int)response.StatusCode < 500) throw Refused(response.StatusCode);
            }

            if (++failures >= _maxAttempts) throw new ChatAttachmentException("The server did not accept the upload after several tries.");
            await Task.Delay(TimeSpan.FromMilliseconds(250 * failures), cancellationToken).ConfigureAwait(false);
            offset = await ReadOffsetAsync(id, offset, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<byte[]?> DownloadAsync(string hash, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        using var get = Request(HttpMethod.Get, $"blobs/{Uri.EscapeDataString(hash)}");
        using var response = await _http.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) return null;
        if (response.Content.Headers.ContentLength is { } length && length > maxBytes) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes) return null;
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private async Task<long> ReadOffsetAsync(string id, long local, CancellationToken cancellationToken)
    {
        try
        {
            using var head = Request(HttpMethod.Head, $"blobs/uploads/{Uri.EscapeDataString(id)}");
            using var response = await _http.SendAsync(head, cancellationToken).ConfigureAwait(false);
            if (response.Headers.TryGetValues("Upload-Offset", out var values)
                && long.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out long offset))
                return offset;
        }
        catch (HttpRequestException)
        {
            // Keep the local offset; the next PATCH answers 409 if it is wrong.
        }

        return local;
    }

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var message = new HttpRequestMessage(method, path);
        if (_credential() is { Length: > 0 } token) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return message;
    }

    private static ChatAttachmentException Refused(HttpStatusCode status) => status switch
    {
        HttpStatusCode.RequestEntityTooLarge => new ChatAttachmentException("The file is larger than this server accepts."),
        HttpStatusCode.TooManyRequests => new ChatAttachmentException("Too many uploads at once. Try again shortly."),
        HttpStatusCode.Unauthorized => new ChatAttachmentException("Sign in again to upload files."),
        _ => new ChatAttachmentException($"The server refused the upload (HTTP {(int)status})."),
    };

    private static string? ReadString(string json, string property)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
