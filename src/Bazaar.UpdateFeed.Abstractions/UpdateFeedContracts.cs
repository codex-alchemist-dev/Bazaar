namespace Bazaar.UpdateFeed;

/// <summary>One client build set to publish: the folder a complete client build wrote, and the release it is.</summary>
/// <param name="SetDirectory">The company output folder with one subfolder per target (doc 37 section 4a).</param>
/// <param name="Version">The release's SemVer.</param>
/// <param name="Channel">One of the release channels (doc 30).</param>
public sealed record UpdateFeedPublishRequest(string SetDirectory, string Version, string Channel);

/// <summary>The outcome of a publish. A refused or failed publish leaves the previous feed in place.</summary>
public sealed record UpdateFeedPublishResult(bool Published, string Summary);

/// <summary>A signature and the fingerprint of the key that made it.</summary>
/// <param name="Envelope">The signature envelope (doc 76 section 6.3 form: format byte, algorithm, key version, signature).</param>
/// <param name="KeyFingerprint">Lowercase hex SHA-256 of the signing public key.</param>
public sealed record UpdateFeedSignature(byte[] Envelope, string KeyFingerprint);

/// <summary>Signs feed artifacts with the company update key (doc 37 section 4e). It lives in Identity's signing service; nothing here holds a key.</summary>
public interface IUpdateFeedSigner
{
    /// <summary>Signs <paramref name="digest"/>, the SHA-256 of one archive. Throws <see cref="UpdateFeedSigningException"/> when the key service refuses.</summary>
    Task<UpdateFeedSignature> SignAsync(ReadOnlyMemory<byte> digest, CancellationToken ct = default);
}

/// <summary>The signing key service refused or is not available.</summary>
public sealed class UpdateFeedSigningException(string message) : Exception(message);

/// <summary>Archives a client build set, signs it and swaps it into the served feed.</summary>
public interface IUpdateFeedPublisher
{
    /// <summary>Publishes. Never throws for a refused or failed publish; it returns the outcome.</summary>
    Task<UpdateFeedPublishResult> PublishAsync(UpdateFeedPublishRequest request, CancellationToken ct = default);
}
