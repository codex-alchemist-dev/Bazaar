using System.Collections.Immutable;

namespace Bazaar.Server.Mail.Quarantine;

/// <summary>The result of screening one inbound message: the decision, and the entry id when it was held.</summary>
/// <param name="Decision">Deliver or Quarantine, with every reason.</param>
/// <param name="EntryId">The id of the quarantine entry, or null when the message was delivered or was a duplicate of a held one.</param>
public sealed record QuarantineOutcome(QuarantineDecision Decision, Guid? EntryId);

/// <summary>
/// Screens inbound mail and holds what fails. It is always on: it takes no setting that can switch it off, and it never
/// consults the optional scam-baiting protocol (doc 22, "Scam-baiting protocol"; doc 45 section 1.11).
/// </summary>
public interface IInboundQuarantineService
{
    /// <summary>Runs the screens, and stores a metadata entry when the message is held.</summary>
    Task<QuarantineOutcome> ScreenAsync(RawMail raw, InboundHeaders headers, string? rfcMessageId, CancellationToken ct);

    /// <summary>Holds a message that could not be parsed within the limits, so it is never partly processed (doc 22 inbound step 2).</summary>
    Task<QuarantineOutcome> HoldAsync(RawMail raw, ImmutableArray<QuarantineReason> reasons, CancellationToken ct);
}

/// <summary>
/// The default <see cref="IInboundQuarantineService"/>. The thresholds may only tighten: a configured value above the shipped
/// default (<c>mail.max_message_bytes</c>, <c>mail.max_attachments</c>) is lowered to it, so a setting cannot loosen the floor.
/// </summary>
public sealed class InboundQuarantineService(IMailQuarantineStore store, InboundQuarantineOptions options, TimeProvider? time = null)
    : IInboundQuarantineService
{
    private static readonly InboundQuarantineOptions _floor = new();

    private readonly InboundQuarantineOptions _effective = Tighten(options);
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>The thresholds in force: the lower of the configured and the shipped value for each.</summary>
    public InboundQuarantineOptions EffectiveOptions => _effective;

    /// <inheritdoc />
    public async Task<QuarantineOutcome> ScreenAsync(RawMail raw, InboundHeaders headers, string? rfcMessageId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(headers);
        var decision = InboundQuarantineRules.Evaluate(headers, _effective);
        if (decision.Action == QuarantineAction.Deliver)
        {
            return new QuarantineOutcome(decision, null);
        }

        var entry = Entry(raw, rfcMessageId, SenderDomainOf(headers.From), decision.Reasons, AuthSummary(headers));
        return new QuarantineOutcome(decision, await store.AddAsync(entry, ct).ConfigureAwait(false) ? entry.Id : null);
    }

    /// <inheritdoc />
    public async Task<QuarantineOutcome> HoldAsync(RawMail raw, ImmutableArray<QuarantineReason> reasons, CancellationToken ct)
    {
        var decision = new QuarantineDecision(QuarantineAction.Quarantine, [.. reasons.Distinct().Order()]);
        var entry = Entry(raw, null, null, decision.Reasons, "spf=none;dkim=none;dmarc=none");
        return new QuarantineOutcome(decision, await store.AddAsync(entry, ct).ConfigureAwait(false) ? entry.Id : null);
    }

    private MailQuarantineEntry Entry(RawMail raw, string? rfcMessageId, string? senderDomain, ImmutableArray<QuarantineReason> reasons, string auth)
    {
        ArgumentNullException.ThrowIfNull(raw);
        return new MailQuarantineEntry(Guid.CreateVersion7(_time.GetUtcNow()), raw.Mailbox, raw.BackendId, rfcMessageId, senderDomain, reasons, auth, raw.ReceivedAt);
    }

    private static InboundQuarantineOptions Tighten(InboundQuarantineOptions configured)
    {
        ArgumentNullException.ThrowIfNull(configured);
        return new InboundQuarantineOptions
        {
            MaxMessageBytes = Math.Min(configured.MaxMessageBytes, _floor.MaxMessageBytes),
            MaxAttachments = Math.Min(configured.MaxAttachments, _floor.MaxAttachments),
        };
    }

    private static string? SenderDomainOf(string? from) =>
        EmailAddressParser.TryParseMailbox(from, out var mailbox) ? mailbox!.Address.Domain : null;

    private static string AuthSummary(InboundHeaders headers) =>
        $"spf={headers.SpfResult ?? "none"};dkim={headers.DkimResult ?? "none"};dmarc={headers.DmarcResult ?? "none"}";
}
