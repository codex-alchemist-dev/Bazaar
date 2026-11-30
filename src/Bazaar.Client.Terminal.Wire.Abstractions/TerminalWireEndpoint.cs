namespace Bazaar.Client.Terminal.Wire;

/// <summary>Where a head attaches to server terminals (doc 55, section 6.1): the company server's socket and the head's credential.</summary>
/// <param name="Server">The socket URL.</param>
/// <param name="Token">The credential sent in <c>hello</c>.</param>
/// <param name="DeviceClass">Device class such as <c>windows</c> or <c>linux</c>.</param>
/// <param name="ClientBuild">Build label sent in <c>hello</c>.</param>
public sealed record TerminalWireEndpoint(Uri Server, string Token, string DeviceClass, string ClientBuild);
