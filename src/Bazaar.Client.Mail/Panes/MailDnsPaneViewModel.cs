using System.Globalization;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Mail.Panes;

/// <summary>
/// The DNS pane (doc 22, DNS checker and Client mail screens WP12, PROPOSED): the mail DNS report as rows with a status chip and
/// the fix hint. Model: <c>{ domain?, rows: [ { kind, status, detail, fix? } ] }</c>, with <c>kind</c> and <c>status</c> as the
/// server's enum names. The server reduces DNS text to safe characters; it is cleaned again here. Malformed data raises
/// <see cref="PaneModelException"/>.
/// </summary>
public sealed class MailDnsPaneViewModel : IMailPaneViewModel
{
    public MailDnsPaneViewModel(PaneDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Kind = descriptor.Kind;
        Title = "Mail DNS";

        var model = MailModelReader.ReadDns(descriptor.Model);
        Domain = model.Domain is null ? null : MailText.Clean(model.Domain, MailText.MaxDomain);
        Rows = model.Rows.Take(MailText.MaxRows).Select(ToRow).ToArray();
    }

    public string Kind { get; }

    public string Title { get; }

    /// <summary>The checked domain, or null when the server sent none.</summary>
    public string? Domain { get; }

    public IReadOnlyList<MailDnsRowViewModel> Rows { get; }

    /// <summary>The counts of each status, as text: <c>1 pass, 1 warn, 1 fail</c>. Statuses with no row are left out.</summary>
    public string Summary
    {
        get
        {
            var parts = Rows
                .GroupBy(r => r.Status)
                .OrderBy(g => g.Key)
                .Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Count()} {StatusWord(g.Key)}"));
            return string.Join(", ", parts);
        }
    }

    public bool IsEmpty => Rows.Count == 0;

    public string EmptyText => "No DNS report yet.";

    private static MailDnsRowViewModel ToRow(MailDnsRow row) => new(
        row.Kind,
        row.Status,
        KindLabel(row.Kind),
        StatusLabel(row.Status),
        MailText.Clean(row.Detail, MailText.MaxDetail),
        row.Fix is null ? null : MailText.Clean(row.Fix, MailText.MaxDetail));

    private static string KindLabel(MailDnsCheckKind kind) => kind switch
    {
        MailDnsCheckKind.Spf => "SPF",
        MailDnsCheckKind.Dkim => "DKIM",
        MailDnsCheckKind.Dmarc => "DMARC",
        MailDnsCheckKind.Ptr => "PTR",
        MailDnsCheckKind.BulkSender => "Bulk sender",
        _ => kind.ToString(),
    };

    private static string StatusLabel(MailDnsCheckStatus status) => status switch
    {
        MailDnsCheckStatus.Pass => "Pass",
        MailDnsCheckStatus.Warn => "Warn",
        MailDnsCheckStatus.Fail => "Fail",
        MailDnsCheckStatus.NotApplicable => "Not applicable",
        _ => status.ToString(),
    };

    private static string StatusWord(MailDnsCheckStatus status) => StatusLabel(status).ToLowerInvariant();
}

/// <summary>
/// One DNS check row. <see cref="StatusLabel"/> is the chip text, so the status is never colour alone; a view maps
/// <see cref="Status"/> to a theme token for the chip colour.
/// </summary>
public sealed record MailDnsRowViewModel(
    MailDnsCheckKind Kind,
    MailDnsCheckStatus Status,
    string KindLabel,
    string StatusLabel,
    string Detail,
    string? Fix);
