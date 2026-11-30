namespace Bazaar.Server.Remote.Wire;

/// <summary>
/// The part this project declares for the Remote module (module manifest rule, section F). It connects the sessions the Remote module
/// issues to the wire socket: the production connection authenticator and the live-socket close on revocation. The host composes it with
/// <c>AddBazaarRemoteWire</c>.
/// </summary>
public static class RemoteWireManifest
{
    /// <summary>Stable id of this part.</summary>
    public const string PartId = "remote-wire";
}
