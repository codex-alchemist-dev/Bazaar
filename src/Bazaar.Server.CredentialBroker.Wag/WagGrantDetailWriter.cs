using System.Text.Json;
using Bazaar.Server.CredentialBroker.Grants;
using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker.Wag;

/// <summary>
/// The WAG side of the grant route's detail seam (<see cref="IGrantDetailWriter"/>; doc 48 section 10 "Grant shape", doc 97 items 3 and 4). It reads the
/// owner-approved <c>wag</c> detail (<c>asIssuer</c>, <c>tokenEndpoint</c>, <c>resources</c>, <c>scopes</c>, <c>includeNickname</c>, <c>includeRoles</c>), checks
/// it, and saves it through <see cref="IWagGrantStore"/> once the base grant exists. The Grants module knows nothing of these types.
/// </summary>
/// <remarks>The base row of a WAG grant is an OAuth credential. Unknown members are refused, so a detail cannot smuggle extra text into the approved arguments.</remarks>
public sealed class WagGrantDetailWriter(IWagGrantStore store, bool allowLoopbackHttp = false) : IGrantDetailWriter
{
    /// <summary>The detail kind name in the grant request.</summary>
    public const string Kind = "wag";

    private const int _maxList = 50;
    private const int _maxText = 2048;
    private static readonly string[] _members = ["asIssuer", "tokenEndpoint", "resources", "scopes", "includeNickname", "includeRoles"];

    /// <inheritdoc />
    public string DetailKind => Kind;

    /// <inheritdoc />
    public string? Check(CredentialKind baseKind, JsonElement body) =>
        baseKind != CredentialKind.OAuth ? "A WAG grant needs an OAuth credential kind." : Parse(body, out _);

    /// <inheritdoc />
    public Task SaveAsync(Guid grantId, JsonElement body, CancellationToken ct = default)
    {
        var problem = Parse(body, out var detail);
        return problem is not null || detail is null
            ? throw new ArgumentException("The WAG grant detail is not valid: " + problem, nameof(body))
            : store.SaveAsync(grantId, detail, ct);
    }

    private string? Parse(JsonElement body, out WagGrantDetail? detail)
    {
        detail = null;
        if (body.ValueKind != JsonValueKind.Object)
        {
            return "The WAG detail must be a JSON object.";
        }

        foreach (var p in body.EnumerateObject())
        {
            if (Array.IndexOf(_members, p.Name) < 0)
            {
                return "The WAG detail has an unknown member.";
            }
        }

        var issuer = Text(body, "asIssuer");
        if (issuer is null || issuer.Length > _maxText || !WagOptions.IsValidIssuer(issuer))
        {
            return "asIssuer must be an https URL with no query or fragment.";
        }

        var endpointText = Text(body, "tokenEndpoint");
        if (endpointText is null || endpointText.Length > _maxText || !Uri.TryCreate(endpointText, UriKind.Absolute, out var endpoint) || !EndpointAllowed(endpoint))
        {
            return "tokenEndpoint must be an absolute https URL" + (allowLoopbackHttp ? " (or loopback http)." : ".");
        }

        if (List(body, "resources") is not { Count: > 0 } resources || resources.Any(r => !IsResource(r)))
        {
            return "resources must be one or more absolute http(s) URIs with no fragment.";
        }

        if (List(body, "scopes") is not { } scopes || scopes.Any(s => !IsScope(s)))
        {
            return "scopes must be a list of scope tokens.";
        }

        var nickname = Flag(body, "includeNickname");
        var roles = Flag(body, "includeRoles");
        if (nickname is null || roles is null)
        {
            return "includeNickname and includeRoles must be true or false when given.";
        }

        detail = new WagGrantDetail(issuer, endpoint, [.. resources.Distinct(StringComparer.Ordinal)], [.. scopes.Distinct(StringComparer.Ordinal)], nickname.Value, roles.Value);
        return null;
    }

    private bool EndpointAllowed(Uri endpoint) =>
        endpoint.UserInfo.Length == 0 && endpoint.Fragment.Length == 0
        && (endpoint.Scheme == Uri.UriSchemeHttps
            || (allowLoopbackHttp && endpoint.Scheme == Uri.UriSchemeHttp
                && System.Net.IPAddress.TryParse(endpoint.IdnHost, out var ip) && System.Net.IPAddress.IsLoopback(ip)));

    private static string? Text(JsonElement body, string name) =>
        body.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool? Flag(JsonElement body, string name) =>
        !body.TryGetProperty(name, out var v) ? false
        : v.ValueKind is JsonValueKind.True ? true
        : v.ValueKind is JsonValueKind.False ? false
        : null;

    private static List<string>? List(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array || v.GetArrayLength() > _maxList)
        {
            return null;
        }

        var list = new List<string>();
        foreach (var item in v.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: > 0 and <= _maxText } text)
            {
                return null;
            }

            list.Add(text);
        }

        return list;
    }

    private static bool IsResource(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.Fragment.Length == 0 && !text.Any(char.IsWhiteSpace);

    private static bool IsScope(string scope) => scope.All(c => c > ' ' && c <= '~' && c is not '"' and not '\\');
}
