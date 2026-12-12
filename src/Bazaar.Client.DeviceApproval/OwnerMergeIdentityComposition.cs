using Bazaar.Client.GitGui.Merge;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.SignIn;

namespace Bazaar.Client.DeviceApproval;

/// <summary>Registers the merge sign-off identity (doc 52, Merge identity). Shared by the Windows and Linux heads.</summary>
public static class OwnerMergeIdentityComposition
{
    /// <summary>
    /// Injects <see cref="IOwnerMergeIdentity"/> for the signed-in person, and nothing when no one is signed in or the principal
    /// has no name and email to sign off with (the merge card then says it cannot approve).
    /// </summary>
    /// <param name="context">The pane context.</param>
    /// <param name="principal">The signed-in principal, read from the session by the caller; null when signed out.</param>
    /// <param name="profile">The per-human sign-off field; null means every field is unset.</param>
    public static PaneModuleContext WithOwnerMergeIdentity(this PaneModuleContext context, MergePrincipal? principal, IMergeProfileStore? profile = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var identity = SessionOwnerMergeIdentity.TryCreate(principal, profile);
        return identity is null ? context : context.With<IOwnerMergeIdentity>(identity);
    }

    /// <summary>
    /// Reads the saved session and, when there is one, resolves its principal with <paramref name="resolvePrincipal"/>, then calls
    /// <c>WithOwnerMergeIdentity</c>. No session means no identity.
    /// </summary>
    public static async Task<PaneModuleContext> WithOwnerMergeIdentityAsync(
        this PaneModuleContext context,
        ISessionStore sessions,
        Func<ClientSession, CancellationToken, Task<MergePrincipal?>> resolvePrincipal,
        IMergeProfileStore? profile = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(resolvePrincipal);
        var session = await sessions.LoadAsync(cancellationToken).ConfigureAwait(false);
        var principal = session is null ? null : await resolvePrincipal(session, cancellationToken).ConfigureAwait(false);
        return context.WithOwnerMergeIdentity(principal, profile);
    }
}
