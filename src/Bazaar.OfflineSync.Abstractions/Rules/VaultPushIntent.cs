namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>A Vault push intent as the Vault module receives it. The offline module carries it and never runs git.</summary>
/// <param name="WriteId">The write that carried the intent (idempotency key).</param>
/// <param name="DeviceId">The device that made the commit.</param>
/// <param name="Repository">The Vault repository the write targets.</param>
/// <param name="Branch">The branch the device pushed.</param>
/// <param name="HeadCommit">The commit the device wants to land.</param>
/// <param name="BaseCommit">The main-branch commit the device started from.</param>
public sealed record VaultPushIntent(Guid WriteId, Guid DeviceId, string Repository, string Branch, string HeadCommit, string BaseCommit);
