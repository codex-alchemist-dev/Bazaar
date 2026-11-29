using System.Text.Json;

namespace Bazaar.Server.EngineDispatch;

/// <summary>
/// The egress rule for <c>http_get</c>: the call's <c>url</c> argument must be an exact allowlisted host. A call with no URL is
/// refused. The dispatcher registers this rule through <see cref="EngineDispatchServiceCollectionExtensions.AddBazaarEngineDispatch"/>.
/// </summary>
public sealed class HttpGetEgressRule : IEngineEgressRule
{
    /// <inheritdoc />
    public string ToolName => "http_get";

    /// <inheritdoc />
    public bool Allows(JsonElement args, IReadOnlySet<string> allowedHosts)
    {
        var url = HostAllowlist.HttpGetUrl(args);
        return url is not null && HostAllowlist.IsAllowed(url, allowedHosts);
    }
}
