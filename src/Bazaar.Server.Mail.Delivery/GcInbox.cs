using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Write;

namespace Bazaar.Server.Mail.Delivery;

/// <summary>
/// Posts the system <c>external_mail</c> message (doc 22 inbound step 6): kind <c>external_mail</c>, author the system, source trust
/// external, payload ids and codes only. The client message id is the mail message id, so a repeat post returns the first event.
/// </summary>
public sealed class GcInboxMailPoster(IGcLogWriter writer) : IInboxMailPoster
{
    /// <summary>The author id of server-written GC rows (the system principal).</summary>
    public static readonly Guid SystemAuthorId = Guid.Empty;

    /// <inheritdoc />
    public async Task<Guid> PostAsync(InboxMailNotice notice, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(notice);
        var request = new AppendRequest(
            notice.Route.InboxGcId,
            GcEventKinds.ExternalMail,
            AuthorKind.System,
            SystemAuthorId,
            SourceTrust.External,
            "mail:" + notice.MailMessageId.ToString("N"))
        {
            PayloadJson = PayloadOf(notice),
        };
        var result = await writer.AppendAsync(request, ct).ConfigureAwait(false);
        return result.MessageId ?? result.EventId;
    }

    /// <summary>The payload: the mail message reference, the sender domain, the time and the screen codes. Never a body, subject or link.</summary>
    internal static string PayloadOf(InboxMailNotice notice)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("mail_message_id", notice.MailMessageId);
            if (notice.SenderDomain is { } domain)
            {
                json.WriteString("sender_domain", domain);
            }
            else
            {
                json.WriteNull("sender_domain");
            }

            json.WriteString("received_at", notice.ReceivedAt);
            json.WriteStartArray("screen_codes");
            foreach (var code in notice.ScreenCodes)
            {
                json.WriteStringValue(code);
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

/// <summary>
/// The shipped router: mailbox to Soul to agent (through <see cref="IMailboxAgentDirectory"/>), then the agent's inbox GC for that address,
/// found or created through <see cref="IGcProvisioner"/> under a deterministic id so a repeat creates nothing twice. No Soul, no agent or
/// no directory means no route, and the delivery module only stores.
/// </summary>
public sealed class GcMailInboxRouter(IMailboxAgentDirectory directory, IGcProvisioner provisioner) : IMailInboxRouter
{
    /// <summary>The GC type key (registered in the GC type table).</summary>
    public const string InboxType = "inbox";

    /// <summary>The metadata key that names the mailbox address.</summary>
    public const string MailboxMetadataKey = "mailbox";

    /// <inheritdoc />
    public async Task<MailInboxRoute?> ResolveAsync(DeliveryMailbox mailbox, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mailbox);
        if (mailbox.SoulId is not { } soul || await directory.AgentForSoulAsync(soul, ct).ConfigureAwait(false) is not { } agent)
        {
            return null;
        }

        var address = mailbox.Address.Address.ToLowerInvariant();
        var existing = await provisioner.FindAsync(InboxType, agent, MailboxMetadataKey, address, ct).ConfigureAwait(false);
        if (existing is { } found)
        {
            return new MailInboxRoute(agent, found);
        }

        var id = InboxIdFor(agent, address);
        await provisioner.CreateAsync(
            id, InboxType, "Mail inbox", new GcPrincipal(agent, PrincipalKind.Agent, "agent"),
            new Dictionary<string, string> { [MailboxMetadataKey] = address }, ct).ConfigureAwait(false);
        return new MailInboxRoute(agent, id);
    }

    /// <summary>A stable id for one agent's inbox GC of one address, so two racing creates name the same GC.</summary>
    internal static Guid InboxIdFor(Guid agent, string address)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("bazaar-mail-inbox|" + agent.ToString("D") + "|" + address));
        return new Guid(hash.AsSpan(0, 16));
    }
}
