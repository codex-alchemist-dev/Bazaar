using Bazaar.Roles.Abstractions;
using Bazaar.Server.Company;

namespace Bazaar.Server.Setup.Host;

/// <summary>
/// Gives the owner the owner role through the roles module (doc 48). <see cref="IRoleService.BootstrapOwnerAsync"/> creates the built-in
/// templates and assigns the role in one atomic step that refuses when a human already holds it, which is the right floor for a first
/// owner. A re-run that finds the human already holding the role is not an error.
/// </summary>
public sealed class RolesOwnerRoleGrant(IRoleService roles, IRoleStore store) : IOwnerRoleGrant
{
    /// <inheritdoc />
    public async Task GrantAsync(Guid ownerId, CancellationToken cancellationToken)
    {
        await roles.EnsureBuiltInTemplatesAsync(cancellationToken).ConfigureAwait(false);
        var role = await store.GetByTemplateAsync(RoleTemplateKeys.Owner, cancellationToken).ConfigureAwait(false);
        if (role is not null)
        {
            var held = await store.AssignmentsForPrincipalAsync(ownerId, cancellationToken).ConfigureAwait(false);
            if (held.Any(assignment => assignment.RoleId == role.Id))
            {
                return;
            }
        }

        await roles.BootstrapOwnerAsync(ownerId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task RevokeAsync(Guid ownerId, CancellationToken cancellationToken)
    {
        var role = await store.GetByTemplateAsync(RoleTemplateKeys.Owner, cancellationToken).ConfigureAwait(false);
        if (role is not null)
        {
            await store.UnassignAsync(ownerId, role.Id, keepOneHuman: false, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Stands in when the host has no roles module: nothing to assign, so setup still creates the owner row.</summary>
internal sealed class NoOwnerRoleGrant : IOwnerRoleGrant
{
    public static NoOwnerRoleGrant Instance { get; } = new();

    public Task GrantAsync(Guid ownerId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task RevokeAsync(Guid ownerId, CancellationToken cancellationToken) => Task.CompletedTask;
}
