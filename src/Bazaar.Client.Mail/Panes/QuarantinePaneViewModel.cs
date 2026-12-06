using System.Globalization;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Mail.Panes;

/// <summary>
/// The quarantine pane (doc 22, Client mail screens WP12, PROPOSED): the daily digest and held-message metadata. There is no
/// body, subject or address anywhere in the model, and the pane has no release command: release is owner-only and goes through
/// the approval path. Model: <c>{ "digest": { held, released, purged, reported, topSenderDomains?, date? }, "items": [ {
/// senderDomain, reasonCodes, authResult, receivedAt, state } ] }</c>. Malformed data raises <see cref="PaneModelException"/>.
/// </summary>
public sealed class QuarantinePaneViewModel : IMailPaneViewModel
{
    public QuarantinePaneViewModel(PaneDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Kind = descriptor.Kind;
        Title = "Quarantine";

        var model = MailModelReader.ReadQuarantine(descriptor.Model);
        Held = model.Digest.Held;
        Released = model.Digest.Released;
        Purged = model.Digest.Purged;
        Reported = model.Digest.Reported;
        DigestDate = model.Digest.Date is null ? null : MailText.Clean(model.Digest.Date, MailText.MaxToken);
        TopSenderDomains = model.Digest.TopSenderDomains
            .Take(MailText.MaxTopDomains)
            .Select(d => new QuarantineDomainRow(MailText.Clean(d.Domain, MailText.MaxDomain), d.Count))
            .ToArray();
        Items = model.Items.Take(MailText.MaxItems).Select(ToRow).ToArray();
        HiddenItemCount = Math.Max(0, model.Items.Count - MailText.MaxItems);
    }

    public string Kind { get; }

    public string Title { get; }

    public int Held { get; }

    public int Released { get; }

    public int Purged { get; }

    public int Reported { get; }

    /// <summary>The ISO day the digest covers (PROPOSED), or null when the server sent none.</summary>
    public string? DigestDate { get; }

    public string DigestSummary =>
        string.Create(CultureInfo.InvariantCulture, $"{(DigestDate is null ? "Digest" : "Digest " + DigestDate)}: {Held} held, {Released} released, {Purged} purged, {Reported} reported");

    public IReadOnlyList<QuarantineDomainRow> TopSenderDomains { get; }

    public IReadOnlyList<QuarantineItemRow> Items { get; }

    /// <summary>Items past the list cap that are not shown.</summary>
    public int HiddenItemCount { get; }

    public bool IsEmpty => Items.Count == 0 && Held + Released + Purged + Reported == 0;

    public string EmptyText => "No quarantined mail.";

    private static QuarantineItemRow ToRow(QuarantineItem item)
    {
        var reasons = item.ReasonCodes.Take(MailText.MaxReasonCodes).Select(r => MailText.Clean(r, MailText.MaxToken)).ToArray();
        var domain = MailText.Clean(item.SenderDomain, MailText.MaxDomain);
        var auth = MailText.Clean(item.AuthResult, MailText.MaxToken * 2);
        var state = item.State.ToString().ToLowerInvariant();
        var time = MailText.Time(item.ReceivedAt);
        var reasonText = reasons.Length == 0 ? "no reason code" : string.Join(", ", reasons);
        return new QuarantineItemRow(domain, reasons, auth, time, state, $"{domain} ({state}): {reasonText}; auth {auth}; {time}");
    }
}

/// <summary>A sender domain with its count of held messages.</summary>
public sealed record QuarantineDomainRow(string Domain, int Count);

/// <summary>One held message as metadata only. <see cref="State"/> is the lower-case word, so the state is never colour alone.</summary>
public sealed record QuarantineItemRow(
    string SenderDomain,
    IReadOnlyList<string> ReasonCodes,
    string AuthResult,
    string ReceivedAt,
    string State,
    string Summary);
