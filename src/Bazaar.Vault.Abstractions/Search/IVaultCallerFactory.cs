using System;

namespace Bazaar.Server.Vault.Search;

/// <summary>
/// Builds the Vault read caller for an agent (doc 18, "Access"). Core asks for a caller through this contract, so it never
/// names the Vault's access rule. The Vault component registers the implementation.
/// </summary>
public interface IVaultCallerFactory
{
    /// <summary>The caller for a read made by an agent: its own areas, the shared areas and its project areas.</summary>
    VaultCaller ForAgent(Guid agentId);
}
