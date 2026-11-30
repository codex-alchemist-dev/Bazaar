using Cdax.Core;

namespace Bazaar.Server.Setup.Host;

/// <summary>Maps the setup module's string actor ids to principals for the settings audit. Setup's contract still carries strings.</summary>
internal static class SetupActorPrincipals
{
    /// <summary>
    /// Canonical <c>kind:id</c> text parses as is. A host-internal id with a colon (for example <c>setup:plan</c>) is a system
    /// principal with the colon replaced; a bare name is the operator's user.
    /// </summary>
    public static Principal From(string actorId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorId);
        if (Principal.TryParse(actorId, out var principal))
            return principal;
        return actorId.Contains(':', StringComparison.Ordinal)
            ? Principal.System(actorId.Replace(':', '.'))
            : Principal.User(actorId);
    }
}
