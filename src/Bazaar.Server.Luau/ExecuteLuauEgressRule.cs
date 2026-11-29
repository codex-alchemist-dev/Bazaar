using System.Text.Json;
using Bazaar.Server.EngineDispatch;

namespace Bazaar.Server.Luau;

/// <summary>
/// The egress rule for <c>execute_luau</c>: every http(s) URL literal in the call's arguments must be on the host allowlist. Concatenated
/// or computed URLs are not detected; the exec owner approval covers those (see <see cref="HostAllowlist.FindUrls"/>).
/// </summary>
public sealed class ExecuteLuauEgressRule : IEngineEgressRule
{
    /// <inheritdoc />
    public string ToolName => "execute_luau";

    /// <inheritdoc />
    public bool Allows(JsonElement args, IReadOnlySet<string> allowedHosts) =>
        HostAllowlist.FindUrls(args).All(u => HostAllowlist.IsAllowed(u, allowedHosts));
}
