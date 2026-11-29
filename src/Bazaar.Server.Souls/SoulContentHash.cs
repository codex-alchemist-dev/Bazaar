using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.Souls;

/// <summary>
/// The content hash of a Soul version (docs/design/07-soul-system.md). It is pure, so the bundle exporter and the version chain
/// share one definition.
/// </summary>
public static class SoulContentHash
{
    /// <summary>SHA-256 (lowercase hex) over the charter hash, a newline, and the canonical preferences.</summary>
    public static string Compute(string charterSha256, string canonicalPreferences) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{charterSha256}\n{canonicalPreferences}")));
}
