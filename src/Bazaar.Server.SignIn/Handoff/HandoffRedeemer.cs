using Bazaar.Roles.Abstractions;
using Bazaar.Server.WebAdmin;
using Cdax.Identity;

namespace Bazaar.Server.SignIn.Handoff;

/// <summary>Adapts <see cref="IHandoffCodeStore"/> to the panel's <see cref="IAdminHandoffRedeemer"/> port. Redeems for the admin audience only.</summary>
public sealed class HandoffRedeemer(IHandoffCodeStore store, TimeProvider time) : IAdminHandoffRedeemer
{
    public async Task<AdminIdentity?> RedeemAsync(string code, CancellationToken ct = default)
    {
        var identity = await store.RedeemAsync(code, SignInAudiences.Admin, time.GetUtcNow(), ct);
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

/// <summary>Fail-closed default until a passkey adapter is registered: no assertion is ever valid.</summary>
public sealed class DenyAllPasskeyVerifier : IPasskeyAssertionVerifier
{
    public Task<SignInIdentity?> VerifyAsync(string challenge, string assertionJson, CancellationToken ct = default) =>
        Task.FromResult<SignInIdentity?>(null);
}
