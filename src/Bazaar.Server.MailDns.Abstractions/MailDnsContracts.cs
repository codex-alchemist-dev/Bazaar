using System.Net;
using System.Text.Json.Serialization;

namespace Bazaar.Server.MailDns;

/// <summary>The mail back end the domain sends through (doc 22). Only used to word the advice; no provider is named.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MailDnsBackendKind>))]
public enum MailDnsBackendKind
{
    /// <summary>A generic IMAP and SMTP account.</summary>
    Generic,

    /// <summary>The Cloudflare Email Routing and HTTPS sender back end.</summary>
    Cloudflare,

    /// <summary>The built-in SMTP and IMAP server.</summary>
    BuiltIn,

    /// <summary>The Bazaar-managed mailbox client.</summary>
    BazaarClient,
}

/// <summary>The checks, in report order.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DnsCheckKind>))]
public enum DnsCheckKind
{
    /// <summary>SPF.</summary>
    Spf,

    /// <summary>DKIM.</summary>
    Dkim,

    /// <summary>DMARC.</summary>
    Dmarc,

    /// <summary>Forward-confirmed reverse DNS (self-hosted only).</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "PTR is the DNS record type; the name is fixed by doc 22.")]
    Ptr,

    /// <summary>Gmail bulk-sender volume threshold.</summary>
    BulkSender,
}

/// <summary>How one check came out. Advice only: a <see cref="Fail"/> never blocks setup.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DnsCheckStatus>))]
public enum DnsCheckStatus
{
    /// <summary>Fine.</summary>
    Pass,

    /// <summary>Works but should be improved, or could not be checked.</summary>
    Warn,

    /// <summary>Wrong or missing.</summary>
    Fail,

    /// <summary>Does not apply to this setup.</summary>
    NotApplicable,
}

/// <summary>What to check. Nothing here names a domain, provider or selector; the operator supplies them.</summary>
/// <param name="Domain">The operator's mail domain.</param>
/// <param name="BackendKind">The back end kind.</param>
/// <param name="DkimSelector">The DKIM selector the sender provides. Null skips the DKIM check.</param>
/// <param name="SpfInclude">The sender's SPF include (the name after <c>include:</c>). Null skips the sender-include rule.</param>
/// <param name="DmarcReportAddress">The address aggregate reports should go to. Null accepts any <c>rua</c> mailto.</param>
/// <param name="SelfHosted">True when the operator runs the sending host (PTR applies).</param>
/// <param name="ExpectedDailyVolume">Messages a day the operator expects to send. Null skips the bulk-sender check.</param>
/// <param name="SendingIp">The sending IP for the PTR check. Null uses the MX hosts' addresses, else the domain's own.</param>
public sealed record MailDnsRequest(
    string Domain,
    MailDnsBackendKind BackendKind,
    string? DkimSelector = null,
    string? SpfInclude = null,
    string? DmarcReportAddress = null,
    bool SelfHosted = false,
    int? ExpectedDailyVolume = null,
    IPAddress? SendingIp = null);

/// <summary>One check's result: a plain-words detail and a fix hint. DNS text inside either is already reduced to safe characters.</summary>
public sealed record DnsCheckResult(DnsCheckKind Kind, DnsCheckStatus Status, string Detail, string? Fix = null);

/// <summary>The checker's answer: one result per check, in <see cref="DnsCheckKind"/> order.</summary>
public sealed record MailDnsReport(string Domain, IReadOnlyList<DnsCheckResult> Results)
{
    /// <summary>How many results have the given status.</summary>
    public int Count(DnsCheckStatus status) => Results.Count(result => result.Status == status);
}

/// <summary>Checks a domain's mail DNS. Never throws for a DNS failure, never writes DNS.</summary>
public interface IMailDnsChecker
{
    /// <summary>Runs every check and returns the report.</summary>
    Task<MailDnsReport> CheckAsync(MailDnsRequest request, CancellationToken cancellationToken);
}

/// <summary>Where the setup step gets the domain to check. The plan holds no domain (it is a mail panel row), so the host supplies this.</summary>
public interface IMailDnsRequestSource
{
    /// <summary>The request for the mail domain, or null when no domain is configured yet.</summary>
    Task<MailDnsRequest?> GetAsync(string backend, CancellationToken cancellationToken);
}
