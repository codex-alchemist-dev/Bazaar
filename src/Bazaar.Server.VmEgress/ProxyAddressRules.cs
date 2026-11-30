using System.Net;
using System.Net.Sockets;

namespace Bazaar.Server.VmEgress;

/// <summary>The rule for a proxy address the guest may be pointed at (doc 16 WP9). Shared by the policy and the options check.</summary>
internal static class ProxyAddressRules
{
    /// <summary>True for a unicast IPv4 or IPv6 address that is not the wildcard, the broadcast address or a multicast group.</summary>
    public static bool IsUsable(IPAddress address) =>
        address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6
        && !address.Equals(IPAddress.Any)
        && !address.Equals(IPAddress.IPv6Any)
        && !address.Equals(IPAddress.Broadcast)
        && !(address.AddressFamily == AddressFamily.InterNetworkV6 ? address.IsIPv6Multicast : address.GetAddressBytes()[0] >= 224);
}
