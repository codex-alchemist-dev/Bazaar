using Cdax.Core;

namespace Bazaar.Server.StatusIncidents.Subscribers;

/// <summary>
/// One address on the operator-managed list (doc 77 section 4.3). The address belongs to someone who is not a member, so it is personal
/// data; the consent note records why it is on the list. There is no public sign-up form.
/// </summary>
public sealed record Subscriber(string Address, string ConsentNote, Principal AddedBy, DateTimeOffset AddedAt);

/// <summary>
/// Persistence of the list and of what was already delivered. No store is shipped yet (doc 77 section 16 has no subscriber table), so the
/// default binding throws and the module does nothing until a store module binds this.
/// </summary>
public interface ISubscriberStore
{
    ValueTask<IReadOnlyList<Subscriber>> ListAsync(CancellationToken ct);

    /// <summary>Adds the subscriber. False when the address is already on the list.</summary>
    ValueTask<bool> AddAsync(Subscriber subscriber, CancellationToken ct);

    /// <summary>Removes the address. False when it was not on the list.</summary>
    ValueTask<bool> RemoveAsync(string address, CancellationToken ct);

    /// <summary>Whether a delivery key was already recorded, so a restart never mails the same update twice.</summary>
    ValueTask<bool> HasDeliveredAsync(string deliveryKey, CancellationToken ct);

    ValueTask RecordDeliveredAsync(string deliveryKey, DateTimeOffset at, CancellationToken ct);
}

/// <summary>What one outbound notice is. The text is public text that already passed the linter at publish.</summary>
public sealed record SubscriberMessage(string DeliveryKey, string To, string Subject, string TextBody);

public enum SubscriberSendOutcome
{
    Sent,

    /// <summary>The mail path had already sent this key.</summary>
    AlreadySent,

    /// <summary>The tier gate wants the owner's approval first; nothing was sent and the notice is retried later.</summary>
    Held,

    /// <summary>No sender, no mailbox or no back end. Nothing was sent (fail closed).</summary>
    Unavailable,

    /// <summary>The mail path refused for good.</summary>
    Refused,
}

/// <summary>Sends one notice through doc 22's external mail path. The default binding is unavailable (fail closed).</summary>
public interface ISubscriberMailSender
{
    ValueTask<SubscriberSendOutcome> SendAsync(SubscriberMessage message, CancellationToken ct);
}

public enum SubscriberOutcome
{
    Ok,
    Denied,
    Invalid,
    Duplicate,
    NotFound,
}

/// <summary>The operator's view of the list. Every call checks a capability and audits (doc 77 sections 4.3 and 14).</summary>
public interface ISubscriberList
{
    ValueTask<SubscriberOutcome> AddAsync(string address, string consentNote, Principal actor, CancellationToken ct);

    ValueTask<SubscriberOutcome> RemoveAsync(string address, Principal actor, CancellationToken ct);

    /// <summary>The list, or null when the actor may not read it.</summary>
    ValueTask<IReadOnlyList<Subscriber>?> ListAsync(Principal actor, CancellationToken ct);
}

/// <summary>Audit kinds of this module. The doc names no subscriber kinds, so these follow the <c>status.*</c> pattern (see the report).</summary>
public static class SubscriberAuditKinds
{
    public const string Add = "status.subscriber.add";
    public const string Remove = "status.subscriber.remove";
    public const string Notify = "status.subscriber.notify";
}
