using Bazaar.Server.Memory.Access;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Vault.Search;

/// <summary>
/// The Vault's <see cref="IVaultCallerFactory"/>. It resolves <see cref="IProjectMembership"/> per call, so a membership source
/// registered after the Vault still applies.
/// </summary>
public sealed class VaultCallerFactory(IServiceProvider services) : IVaultCallerFactory
{
    public VaultCaller ForAgent(Guid agentId) =>
        VaultAccess.ForAgent(agentId, services.GetService<IProjectMembership>());
}
