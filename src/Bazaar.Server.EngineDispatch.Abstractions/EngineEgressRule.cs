using System.Text.Json;

namespace Bazaar.Server.EngineDispatch;

/// <summary>
/// The network check one engine tool contributes (doc 20, Exfiltration). A module that offers a tool which can reach the network
/// registers one rule for that tool name. The dispatcher looks rules up by tool name and asks the matching one; a tool with no
/// registered rule has no egress check. Rules only answer the question. The dispatcher still applies the host allowlist it was
/// configured with, and any failure to answer denies the call.
/// </summary>
public interface IEngineEgressRule
{
    /// <summary>The tool name this rule covers, exactly as the call carries it. Two rules for one name fail when the dispatcher is built.</summary>
    string ToolName { get; }

    /// <summary>
    /// True only when every network target the call's arguments name is on <paramref name="allowedHosts"/> (normalised host names,
    /// see <see cref="HostAllowlist"/>). A rule whose tool needs a target and finds none answers false.
    /// </summary>
    bool Allows(JsonElement args, IReadOnlySet<string> allowedHosts);
}
