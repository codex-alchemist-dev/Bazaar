namespace Bazaar.Server.Git;

/// <summary>
/// Marks the calls a server makes on the owner's signed instruction (doc 14, "Owner merge credential"; doc 21, "Merge request path"
/// [PROPOSED]). The owner-signed merge gate opens one around its forge reads and the merge write, so a credential source hands out the
/// owner-class credential for those calls and for no others. The flag is ambient (it follows the async flow) and is set only by host code, never from
/// a request, a tool argument or an agent message, so no agent can open it.
/// </summary>
public static class OwnerCredentialScope
{
    private static readonly AsyncLocal<bool> _active = new();

    /// <summary>The reserved name of the owner-class merge credential in the secret store (<c>github-app.owner-merge</c> for the owner App form). Identity's minter keeps the same literal.</summary>
    public const string CredentialName = "owner-merge";

    /// <summary>True while a scope opened by <see cref="Use"/> is open on this async flow.</summary>
    public static bool Active => _active.Value;

    /// <summary>Opens the scope. Dispose restores the previous state.</summary>
    public static IDisposable Use()
    {
        var previous = _active.Value;
        _active.Value = true;
        return new Restore(previous);
    }

    private sealed class Restore(bool previous) : IDisposable
    {
        public void Dispose() => _active.Value = previous;
    }
}
