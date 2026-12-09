using System.Text;

namespace Bazaar.Server.CredentialBroker;

/// <summary>
/// The shape, name and host set of an injected-header lease (doc 14 "Injection beyond cookies", PROPOSED). They travel in the lease request's
/// <see cref="BrokerLeaseRequest.Permissions"/> under the keys below, and in the lease target as one string the proxy side decodes. The lease
/// never holds the secret value.
/// </summary>
/// <param name="Shape">One of <see cref="Bearer"/>, <see cref="ApiKey"/>, <see cref="Basic"/> or <see cref="Cookie"/>.</param>
/// <param name="Name">Header name (<see cref="ApiKey"/>) or cookie name (<see cref="Cookie"/>); empty for the other shapes.</param>
/// <param name="Hosts">Exact lower-case host names the value may be sent to.</param>
public sealed record InjectedHeaderLease(string Shape, string Name, IReadOnlyList<string> Hosts)
{
    /// <summary>Permission key for the shape.</summary>
    public const string ShapeKey = "shape";

    /// <summary>Permission key for the header or cookie name.</summary>
    public const string NameKey = "name";

    /// <summary>Permission key for the comma-separated host set.</summary>
    public const string HostsKey = "hosts";

    /// <summary><c>Authorization: Bearer</c>.</summary>
    public const string Bearer = "bearer";

    /// <summary>A named API-key header.</summary>
    public const string ApiKey = "api_key";

    /// <summary><c>Authorization: Basic</c>.</summary>
    public const string Basic = "basic";

    /// <summary>One named cookie.</summary>
    public const string Cookie = "cookie";

    /// <summary>Most hosts one lease may name.</summary>
    public const int MaxHosts = 8;

    /// <summary>Reads and checks the lease shape from a request's permissions. Returns null and a reason when it is not well formed.</summary>
    public static InjectedHeaderLease? TryFromPermissions(IReadOnlyDictionary<string, string> permissions, out string? problem)
    {
        problem = null;
        if (!permissions.TryGetValue(ShapeKey, out var shape) || shape is not (Bearer or ApiKey or Basic or Cookie))
        {
            problem = "shape must be bearer, api_key, basic or cookie";
            return null;
        }

        permissions.TryGetValue(NameKey, out var name);
        name ??= string.Empty;
        var needsName = shape is ApiKey or Cookie;
        if (needsName ? !ValidName(name) : name.Length != 0)
        {
            problem = needsName ? "a valid header or cookie name is required" : "this shape takes no name";
            return null;
        }

        if (!permissions.TryGetValue(HostsKey, out var hostText) || string.IsNullOrWhiteSpace(hostText))
        {
            problem = "a host set is required";
            return null;
        }

        var hosts = hostText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToList();
        if (hosts.Count is 0 or > MaxHosts || !hosts.TrueForAll(ValidHost))
        {
            problem = "hosts must be 1 to 8 exact lower-case host names (no wildcard, no address literal, no port)";
            return null;
        }

        return new(shape, name, hosts);
    }

    /// <summary>The lease target: <c>shape|name|host,host|service/lease</c>.</summary>
    public string Encode(string service, string leaseId) => string.Join('|', Shape, Name, string.Join(',', Hosts), service + "/" + leaseId);

    /// <summary>Decodes a lease target made by <see cref="Encode"/>. Returns null for anything else.</summary>
    public static InjectedHeaderLease? TryDecode(string target, out string? leaseId)
    {
        leaseId = null;
        var parts = target.Split('|');
        if (parts.Length != 4)
        {
            return null;
        }

        var map = new Dictionary<string, string> { [ShapeKey] = parts[0], [NameKey] = parts[1], [HostsKey] = parts[2] };
        var lease = TryFromPermissions(map, out _);
        var slash = parts[3].LastIndexOf('/');
        if (lease is null || slash < 0)
        {
            return null;
        }

        leaseId = parts[3][(slash + 1)..];
        return lease;
    }

    private static bool ValidName(string name)
    {
        if (name.Length is 0 or > 64)
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            {
                return false;
            }
        }

        // The proxy sets Host and the body framing itself; a lease must not name them. Cookie is set by the cookie shape.
        return !name.Equals("Host", StringComparison.OrdinalIgnoreCase)
            && !name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
            && !name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ValidHost(string host)
    {
        if (host.Length is 0 or > 253 || host[0] == '.' || host[^1] == '.' || host.All(c => char.IsAsciiDigit(c) || c == '.'))
        {
            return false;
        }

        foreach (var label in host.Split('.'))
        {
            if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-')
            {
                return false;
            }

            foreach (var c in label)
            {
                if (!(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Shows the shape and hosts, never a value.</summary>
    public override string ToString() => new StringBuilder().Append("InjectedHeaderLease(").Append(Shape).Append(", ").Append(Name).Append(", ").AppendJoin(',', Hosts).Append(')').ToString();
}
