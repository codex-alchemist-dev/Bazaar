using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.Souls;

/// <summary>
/// The charter text of the Soul an agent runs under (doc 07 "Soul record parts"; doc 06 "Context assembly": the System section
/// carries the Soul). The charter is a Vault file; <c>soul_versions</c> keeps its SHA-256 (doc 07, Q7). The turn loop depends on
/// this interface only.
/// </summary>
public interface ISoulCharterSource
{
    /// <summary>
    /// The charter text of the agent's current Soul version, or null when the agent has no Soul binding or version, or the version
    /// has no charter file. Throws <see cref="SoulCharterIntegrityException"/> when the file does not match the recorded hash.
    /// </summary>
    ValueTask<string?> ReadCharterAsync(Guid agentId, CancellationToken cancellationToken);
}

/// <summary>Writes the charter file for a new Soul version (doc 07 "Versioning": text in the Vault, hash in <c>soul_versions</c>).</summary>
public interface ISoulCharterWriter
{
    /// <summary>Writes (or updates) the agent's charter page and returns the charter hash to record in the version row.</summary>
    Task<string> WriteCharterAsync(Guid agentId, string charterText, string author, CancellationToken cancellationToken);
}

/// <summary>The charter file differs from the hash the Soul version recorded. The turn must not run with unverified text.</summary>
public sealed class SoulCharterIntegrityException(string message) : InvalidOperationException(message);

/// <summary>The one charter hash rule: SHA-256 (lowercase hex) of the UTF-8 charter text with LF line endings and no trailing whitespace.</summary>
public static class SoulCharterHash
{
    /// <summary>The text exactly as it is hashed and stored.</summary>
    public static string Normalize(string charterText)
    {
        ArgumentNullException.ThrowIfNull(charterText);
        return charterText.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();
    }

    /// <summary>The recorded hash of a charter.</summary>
    public static string Compute(string charterText) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(charterText))));

    /// <summary>The Vault path of an agent's charter (doc 18 layout).</summary>
    public static string PathFor(Guid agentId) => $"agents/{agentId:D}/charter.md";
}
