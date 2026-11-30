namespace Bazaar.Server.Company;

/// <summary>
/// The seam through which the owner step gives the new owner the owner role (doc 48, roles). Setup creates the <c>human</c> row; the
/// permission system decides who is the owner by a role assignment, so without this the server's local gate and the TUI dashboard
/// never see the owner. The roles module provides the implementation; a host without it leaves the seam out and the step skips it.
/// </summary>
public interface IOwnerRoleGrant
{
    /// <summary>Creates the built-in role templates if missing and assigns the owner role to <paramref name="ownerId"/>. Idempotent when that human already holds it.</summary>
    Task GrantAsync(Guid ownerId, CancellationToken cancellationToken);

    /// <summary>Rollback: removes that assignment. Does nothing when it is not there.</summary>
    Task RevokeAsync(Guid ownerId, CancellationToken cancellationToken);
}
