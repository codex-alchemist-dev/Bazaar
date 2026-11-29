using Bazaar.Server.WebAdmin;
using Bazaar.Roles.Abstractions;
using Cdax.Identity;

namespace Bazaar.Server.SignIn.Postgres;

/// <summary>
/// The panel's <see cref="IAdminHandoffRedeemer"/> over <see cref="IHandoffCodeStore"/>, for a process that holds the shared store but
/// not the sign-in module (the bazaar-tui host). Redeems for the admin audience only, like the sign-in module's own adapter.
/// </summary>
public sealed class PostgresAdminHandoffRedeemer(IHandoffCodeStore store, TimeProvider time) : IAdminHandoffRedeemer
{
    public async Task<AdminIdentity?> RedeemAsync(string code, CancellationToken ct = default)
    {
        var identity = await store.RedeemAsync(code, SignInAudiences.Admin, time.GetUtcNow(), ct).ConfigureAwait(false);
        return identity is null ? null : new AdminIdentity(identity.PrincipalId, ToAdminKind(identity.Kind), identity.DeviceId);
    }

    // A passkey signs in a person, which the panel calls Human.
    private static PrincipalKind ToAdminKind(Cdax.Core.PrincipalKind kind) => kind switch
    {
        Cdax.Core.PrincipalKind.User => PrincipalKind.Human,
        Cdax.Core.PrincipalKind.Agent => PrincipalKind.Agent,
        Cdax.Core.PrincipalKind.Service => PrincipalKind.Service,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "No panel role for this principal kind."),
    };
}
