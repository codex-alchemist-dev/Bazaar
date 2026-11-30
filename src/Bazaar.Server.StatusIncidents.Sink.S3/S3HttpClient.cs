using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Bazaar.Server.StatusIncidents.Sink.S3;

/// <summary>
/// Path-style S3 requests (<c>PUT</c> and <c>HEAD</c> of an object, <c>HEAD</c> of the bucket) signed with <see cref="AwsSigV4"/> over an
/// injected <see cref="HttpClient"/>. No SDK. The secret key signs one request and is not stored.
/// </summary>
public sealed class S3HttpClient(HttpClient http, TimeProvider clock) : IS3ObjectClient
{
    public async ValueTask<string?> GetStoredSha256Async(S3Options target, string key, S3Credentials credentials, CancellationToken ct)
    {
        using var request = Build(HttpMethod.Head, target, key, credentials, AwsSigV4.EmptyPayloadHash, null);
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        Check(response);
        return response.Headers.TryGetValues("x-amz-meta-sha256", out var values) ? values.FirstOrDefault() : null;
    }

    public async ValueTask PutObjectAsync(
        S3Options target, string key, ReadOnlyMemory<byte> bytes, string contentType, string cacheControl, string sha256, S3Credentials credentials, CancellationToken ct)
    {
        var payloadHash = AwsSigV4.Hex(SHA256.HashData(bytes.Span));
        using var request = Build(HttpMethod.Put, target, key, credentials, payloadHash, sha256);
        var content = new ByteArrayContent(bytes.ToArray());
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        request.Content = content;
        request.Headers.TryAddWithoutValidation("Cache-Control", cacheControl);
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        Check(response);
    }

    public async ValueTask<bool> BucketReachableAsync(S3Options target, S3Credentials credentials, CancellationToken ct)
    {
        using var request = Build(HttpMethod.Head, target, null, credentials, AwsSigV4.EmptyPayloadHash, null);
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        Check(response);
        return true;
    }

    /// <summary>The canonical URI of an object (or bucket) in path style: each segment percent-encoded.</summary>
    public static string CanonicalUri(string bucket, string? key) =>
        "/" + Uri.EscapeDataString(bucket) + (key is null ? string.Empty : "/" + string.Join('/', key.Split('/').Select(Uri.EscapeDataString)));

    private HttpRequestMessage Build(HttpMethod method, S3Options target, string? key, S3Credentials credentials, string payloadHash, string? metaSha256)
    {
        var endpoint = new Uri(target.Endpoint);
        var canonicalUri = CanonicalUri(target.Bucket, key);
        var now = clock.GetUtcNow();
        var signed = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = endpoint.Authority,
            ["x-amz-content-sha256"] = payloadHash,
            ["x-amz-date"] = AwsSigV4.AmzDate(now),
        };
        if (metaSha256 is not null)
        {
            signed["x-amz-meta-sha256"] = metaSha256;
        }

        var authorization = AwsSigV4.Authorization(method.Method, canonicalUri, string.Empty, signed, payloadHash, now, target.Region, "s3", credentials);
        var request = new HttpRequestMessage(method, new Uri(endpoint, canonicalUri));
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
        request.Headers.TryAddWithoutValidation("x-amz-date", signed["x-amz-date"]);
        if (metaSha256 is not null)
        {
            request.Headers.TryAddWithoutValidation("x-amz-meta-sha256", metaSha256);
        }

        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        return request;
    }

    private static void Check(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        throw new S3SinkException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "auth",
            HttpStatusCode.NotFound => "not-found",
            HttpStatusCode.TooManyRequests => "rate-limit",
            _ => "http-" + (int)response.StatusCode,
        });
    }
}
