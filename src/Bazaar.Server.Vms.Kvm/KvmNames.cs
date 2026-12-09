using System.Text.RegularExpressions;

namespace Bazaar.Server.Vms.Kvm;

/// <summary>
/// Names the backend gives to libvirt objects. The shapes are fixed, so a name that reaches the host adapter is never free text:
/// the adapter validates with the same patterns and refuses anything else.
/// </summary>
public static partial class KvmNames
{
    public const string DomainPrefix = "bazaar-";

    public const string CheckpointPrefix = "bazaar-cp-";

    public const string BridgePrefix = "bzb";

    public const string TapPrefix = "bz";

    public static string Domain(Guid id) => DomainPrefix + id.ToString("N");

    public static string Checkpoint(Guid id) => CheckpointPrefix + id.ToString("N");

    /// <summary>
    /// The per-agent host-only bridge (doc 16, "Guest interface"): <c>bzb</c> plus the first 12 hex digits of the SHA-256 of the agent id's
    /// canonical text. Stable for an agent, 15 characters, the same name on every call.
    /// </summary>
    public static string Bridge(Guid agentId) =>
        BridgePrefix + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(agentId.ToString("D"))).AsSpan(0, 6)).ToLowerInvariant();

    /// <summary>The domain's host-only tap NIC: <c>bz</c> plus the first 12 hex digits of its VM id (15 characters).</summary>
    public static string Tap(Guid vmId) => TapPrefix + vmId.ToString("N")[..12];

    public static bool IsBridgeName(string name) => !string.IsNullOrEmpty(name) && BridgePattern().IsMatch(name);

    public static bool IsTapName(string name) => !string.IsNullOrEmpty(name) && TapPattern().IsMatch(name);

    public static bool IsDomainName(string name) => !string.IsNullOrEmpty(name) && DomainPattern().IsMatch(name);

    public static bool IsCheckpointName(string name) => !string.IsNullOrEmpty(name) && CheckpointPattern().IsMatch(name);

    [GeneratedRegex("^bazaar-[0-9a-f]{32}\\z")]
    private static partial Regex DomainPattern();

    [GeneratedRegex("^bazaar-cp-[0-9a-f]{32}\\z")]
    private static partial Regex CheckpointPattern();

    [GeneratedRegex("^bzb[0-9a-f]{12}\\z")]
    private static partial Regex BridgePattern();

    [GeneratedRegex("^bz[0-9a-f]{12}\\z")]
    private static partial Regex TapPattern();
}
