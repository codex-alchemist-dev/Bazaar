using Cdax.Settings;

namespace Bazaar.Server.Mail.Delivery;

/// <summary>
/// Routes a mailbox by the operator map <see cref="DeliverySettings.MailboxAgents"/> (address to agent and inbox GC). An address the map does
/// not name has no route here. A stored map that no longer validates throws, so delivery answers "try later" and mail waits at the sender
/// instead of being routed by a damaged map.
/// </summary>
public sealed class SettingsMailInboxRouter(ISettingStore settings) : IMailInboxRouter
{
    /// <inheritdoc />
    public async Task<MailInboxRoute?> ResolveAsync(DeliveryMailbox mailbox, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mailbox);
        var entries = await settings.GetAsync(DeliverySettings.MailboxAgents, cancellationToken: ct).ConfigureAwait(false);
        var address = mailbox.Address.Address.ToLowerInvariant();
        foreach (var entry in entries)
        {
            if (string.Equals(entry.Address, address, StringComparison.Ordinal))
            {
                return DeliverySettings.ToRoute(entry);
            }
        }

        return null;
    }
}

/// <summary>Tries the first router, and the second when the first has no route.</summary>
public sealed class FallbackMailInboxRouter(IMailInboxRouter first, IMailInboxRouter second) : IMailInboxRouter
{
    /// <inheritdoc />
    public async Task<MailInboxRoute?> ResolveAsync(DeliveryMailbox mailbox, CancellationToken ct) =>
        await first.ResolveAsync(mailbox, ct).ConfigureAwait(false) ?? await second.ResolveAsync(mailbox, ct).ConfigureAwait(false);
}
