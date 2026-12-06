using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.StatusIncidents.Sink.S3;

/// <summary>An access key pair parsed from the one-publish credential lease (<c>accessKeyId:secretAccessKey</c>).</summary>
public sealed record S3Credentials(string AccessKeyId, string SecretAccessKey)
{
    public static S3Credentials? Parse(string lease)
    {
        var colon = lease.IndexOf(':', StringComparison.Ordinal);
        return colon <= 0 || colon == lease.Length - 1 ? null : new S3Credentials(lease[..colon], lease[(colon + 1)..]);
    }
}

/// <summary>AWS Signature Version 4 with the BCL only (HMAC-SHA256). Enough for S3 object <c>PUT</c> and <c>HEAD</c> and bucket <c>HEAD</c>.</summary>
public static class AwsSigV4
{
    public const string EmptyPayloadHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    /// <summary>The <c>x-amz-date</c> value.</summary>
    public static string AmzDate(DateTimeOffset now) => now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The <c>Authorization</c> header value. <paramref name="headers"/> holds lower-case names and trimmed values of every signed header.</summary>
    public static string Authorization(
        string method,
        string canonicalUri,
        string canonicalQuery,
        IReadOnlyDictionary<string, string> headers,
        string payloadHash,
        DateTimeOffset now,
        string region,
        string service,
        S3Credentials credentials)
    {
        var amzDate = AmzDate(now);
        var dateStamp = amzDate[..8];
        var sorted = headers.OrderBy(h => h.Key, StringComparer.Ordinal).ToList();
        var canonicalHeaders = string.Concat(sorted.Select(h => $"{h.Key}:{h.Value}\n"));
        var signedHeaders = string.Join(';', sorted.Select(h => h.Key));
        var canonicalRequest = string.Join('\n', method, canonicalUri, canonicalQuery, canonicalHeaders, signedHeaders, payloadHash);
        var scope = $"{dateStamp}/{region}/{service}/aws4_request";
        var stringToSign = string.Join('\n', "AWS4-HMAC-SHA256", amzDate, scope, Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest))));

        var key = Hmac(Encoding.UTF8.GetBytes("AWS4" + credentials.SecretAccessKey), dateStamp);
        key = Hmac(key, region);
        key = Hmac(key, service);
        key = Hmac(key, "aws4_request");
        var signature = Hex(Hmac(key, stringToSign));
        return $"AWS4-HMAC-SHA256 Credential={credentials.AccessKeyId}/{scope},SignedHeaders={signedHeaders},Signature={signature}";
    }

    public static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(bytes);

    private static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));
}
