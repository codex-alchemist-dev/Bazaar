using System.Net;
using System.Text;

namespace Bazaar.Server.MailDns;

/// <summary>
/// The mail DNS checker (doc 22, DNS checker module). Reads DNS through <see cref="IDnsResolver"/>, never writes it, and never lets a
/// resolver failure escape: a failed lookup becomes a <see cref="DnsCheckStatus.Warn"/> ("could not be checked") or, for a missing
/// required record, a <see cref="DnsCheckStatus.Fail"/>. DNS text is untrusted: it is parsed, never executed, and reduced to letters,
/// digits and <c>.-_:</c> before it appears in a message.
/// </summary>
public sealed class MailDnsChecker(IDnsResolver resolver) : IMailDnsChecker
{
    /// <summary>Gmail bulk-sender threshold: messages a day above which the checker warns [RESEARCHED].</summary>
    public const int BulkSenderDailyThreshold = 5000;

    /// <summary>The SPF walk stops after this many DNS-querying terms (RFC 7208 section 4.6.4).</summary>
    public const int MaxSpfLookups = 10;

    /// <summary>The SPF walk stops after this many nested include or redirect levels.</summary>
    public const int MaxSpfDepth = 10;

    /// <summary>The SPF walk stops after this many TXT fetches.</summary>
    public const int MaxSpfFetches = 16;

    /// <summary>At most this many records of an answer are read.</summary>
    public const int MaxRecordsPerAnswer = 32;

    /// <summary>A TXT record longer than this is cut before it is parsed.</summary>
    public const int MaxTxtChars = 4096;

    private const int _maxMxHosts = 4;
    private const int _maxPtrNames = 4;
    private const int _maxSendingIps = 8;
    private const int _maxShownChars = 64;

    /// <inheritdoc />
    public async Task<MailDnsReport> CheckAsync(MailDnsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var domain = NormalizeDomain(request.Domain);
        var shown = domain is null ? "(invalid)" : Safe(domain);
        var results = new List<DnsCheckResult>(5);
        if (domain is null)
        {
            results.Add(Invalid(DnsCheckKind.Spf));
            results.Add(string.IsNullOrWhiteSpace(request.DkimSelector) ? NoSelector() : Invalid(DnsCheckKind.Dkim));
            results.Add(Invalid(DnsCheckKind.Dmarc));
            results.Add(request.SelfHosted ? Invalid(DnsCheckKind.Ptr) : PtrNotApplicable());
        }
        else
        {
            results.Add(await CheckSpfAsync(domain, request, cancellationToken).ConfigureAwait(false));
            results.Add(await CheckDkimAsync(domain, request, cancellationToken).ConfigureAwait(false));
            results.Add(await CheckDmarcAsync(domain, request, cancellationToken).ConfigureAwait(false));
            results.Add(await CheckPtrAsync(domain, request, cancellationToken).ConfigureAwait(false));
        }

        results.Add(CheckBulk(request));
        return new MailDnsReport(shown, results);
    }

    private static DnsCheckResult Invalid(DnsCheckKind kind) =>
        new(kind, DnsCheckStatus.Fail, "The mail domain is not a valid DNS name.", "Enter the domain as a plain name such as example.com.");

    private static DnsCheckResult NoSelector() =>
        new(DnsCheckKind.Dkim, DnsCheckStatus.NotApplicable, "No DKIM selector was given, so DKIM was not checked.", "Enter the selector the sender provides to check DKIM.");

    private static DnsCheckResult PtrNotApplicable() =>
        new(DnsCheckKind.Ptr, DnsCheckStatus.NotApplicable, "Reverse DNS only applies when you host the sending server yourself.");

    // ----- SPF -----

    private async Task<DnsCheckResult> CheckSpfAsync(string domain, MailDnsRequest request, CancellationToken ct)
    {
        var walk = new SpfWalk(this, ct);
        var all = await walk.WalkAsync(domain, 0, true).ConfigureAwait(false);
        var issues = walk.Issues;
        if (!walk.TopUnresolved)
        {
            if (all is null && !walk.Stopped && !issues.Any(issue => issue.Status == DnsCheckStatus.Fail))
            {
                issues.Add(new Issue(DnsCheckStatus.Fail, "The SPF record has no all term, so receivers are not told what to do with other senders.", "End the record with -all."));
            }
            else
            {
                switch (all)
                {
                    case '~':
                        issues.Add(new Issue(DnsCheckStatus.Warn, "The SPF record ends with ~all (soft fail).", "Once mail flows correctly, change it to -all."));
                        break;
                    case '+' or '?':
                        issues.Add(new Issue(DnsCheckStatus.Fail, $"The SPF record ends with {all}all, which lets any server send as this domain or says nothing about it.", "End the record with -all."));
                        break;
                }
            }

            AddSenderIncludeIssues(walk.TopIncludes, request.SpfInclude, issues);
        }

        return Combine(DnsCheckKind.Spf, issues, "SPF is one record that ends with -all.");
    }

    private static void AddSenderIncludeIssues(List<string> topIncludes, string? sender, List<Issue> issues)
    {
        if (string.IsNullOrWhiteSpace(sender))
        {
            return;
        }

        var wanted = sender.Trim().TrimEnd('.');
        if (!topIncludes.Any(name => name.Equals(wanted, StringComparison.OrdinalIgnoreCase)))
        {
            issues.Add(new Issue(DnsCheckStatus.Fail, $"The SPF record does not include the sender ({Safe(wanted)}).", $"Add include:{Safe(wanted)} to the SPF record."));
        }

        var extras = topIncludes.Count(name => !name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (extras > 0)
        {
            issues.Add(new Issue(DnsCheckStatus.Warn, $"The SPF record includes {extras} other sender(s) besides the one you configured.", "Remove includes for services that do not send mail for this domain."));
        }
    }

    private sealed class SpfWalk(MailDnsChecker owner, CancellationToken ct)
    {
        private readonly HashSet<string> _active = new(StringComparer.OrdinalIgnoreCase);
        private int _lookups;
        private int _fetches;

        public List<Issue> Issues { get; } = [];

        public List<string> TopIncludes { get; } = [];

        public bool TopUnresolved { get; private set; }

        public bool Stopped { get; private set; }

        public async Task<char?> WalkAsync(string name, int depth, bool top)
        {
            if (depth > MaxSpfDepth)
            {
                Stop("The SPF record nests includes more than 10 levels deep.");
                return null;
            }

            if (_fetches >= MaxSpfFetches)
            {
                Stop("The SPF record needs more than 16 DNS fetches to resolve.");
                return null;
            }

            _fetches++;
            _active.Add(name);
            try
            {
                var txt = await owner.TxtAsync(name, ct).ConfigureAwait(false);
                var shown = Safe(name);
                switch (txt.Status)
                {
                    case DnsLookupStatus.Timeout or DnsLookupStatus.ServFail:
                        TopUnresolved |= top;
                        Issues.Add(new Issue(DnsCheckStatus.Warn, $"The SPF record at {shown} could not be checked (the DNS lookup failed).", "Run the check again later."));
                        return null;
                    case DnsLookupStatus.NxDomain:
                        TopUnresolved |= top;
                        Issues.Add(new Issue(DnsCheckStatus.Fail, top ? "The domain has no DNS entry, so there is no SPF record." : $"The SPF include {shown} does not exist.", top ? "Create the domain's DNS zone, then add an SPF record." : "Remove or correct the include."));
                        return null;
                }

                var records = txt.Records.Where(IsSpf).ToList();
                if (records.Count == 0)
                {
                    TopUnresolved |= top;
                    Issues.Add(new Issue(DnsCheckStatus.Fail, top ? "No SPF record was found." : $"The SPF include {shown} has no SPF record.", top ? "Publish one TXT record starting with v=spf1." : "Remove or correct the include."));
                    return null;
                }

                if (records.Count > 1)
                {
                    TopUnresolved |= top;
                    Issues.Add(new Issue(DnsCheckStatus.Fail, $"{records.Count} SPF records were found at {shown}; there must be exactly one.", "Merge them into a single v=spf1 record."));
                    return null;
                }

                return await ReadTermsAsync(records[0], depth, top).ConfigureAwait(false);
            }
            finally
            {
                _active.Remove(name);
            }
        }

        private async Task<char?> ReadTermsAsync(string record, int depth, bool top)
        {
            char? all = null;
            string? redirect = null;
            foreach (var raw in record.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1))
            {
                if (Stopped)
                {
                    return null;
                }

                var qualifier = raw[0] is '+' or '-' or '~' or '?' ? raw[0] : '+';
                var term = raw[0] is '+' or '-' or '~' or '?' ? raw[1..] : raw;
                var colon = term.IndexOfAny([':', '=', '/']);
                var mechanism = (colon < 0 ? term : term[..colon]).ToLowerInvariant();
                var argument = colon >= 0 && term[colon] != '/' ? term[(colon + 1)..] : string.Empty;
                switch (mechanism)
                {
                    case "all":
                        all ??= qualifier;
                        break;
                    case "include":
                        if (top)
                        {
                            TopIncludes.Add(argument.TrimEnd('.'));
                        }

                        if (!Count())
                        {
                            return null;
                        }

                        await FollowAsync(argument, depth).ConfigureAwait(false);
                        break;
                    case "redirect":
                        redirect = argument;
                        break;
                    case "a" or "mx" or "ptr" or "exists":
                        if (!Count())
                        {
                            return null;
                        }

                        break;
                }
            }

            if (all is null && redirect is not null)
            {
                if (!Count())
                {
                    return null;
                }

                return await FollowAsync(redirect, depth).ConfigureAwait(false);
            }

            return all;
        }

        private async Task<char?> FollowAsync(string target, int depth)
        {
            var name = target.Trim().TrimEnd('.');
            if (name.Length == 0)
            {
                return null;
            }

            if (_active.Contains(name))
            {
                Issues.Add(new Issue(DnsCheckStatus.Fail, $"The SPF record includes itself in a loop through {Safe(name)}.", "Remove the circular include."));
                return null;
            }

            return await WalkAsync(name, depth + 1, false).ConfigureAwait(false);
        }

        private bool Count()
        {
            if (++_lookups > MaxSpfLookups)
            {
                Stop("The SPF record needs more than 10 DNS lookups, so receivers will reject it.");
                return false;
            }

            return true;
        }

        private void Stop(string detail)
        {
            if (!Stopped)
            {
                Issues.Add(new Issue(DnsCheckStatus.Fail, detail, "Remove includes, or replace them with ip4 and ip6 ranges, to bring the record under the limit."));
            }

            Stopped = true;
        }
    }

    private static bool IsSpf(string text) =>
        text.StartsWith("v=spf1", StringComparison.OrdinalIgnoreCase) && (text.Length == 6 || text[6] == ' ');

    // ----- DKIM -----

    private async Task<DnsCheckResult> CheckDkimAsync(string domain, MailDnsRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.DkimSelector))
        {
            return NoSelector();
        }

        var selector = request.DkimSelector.Trim();
        if (!IsValidSelector(selector))
        {
            return new DnsCheckResult(DnsCheckKind.Dkim, DnsCheckStatus.Fail, "The DKIM selector is not a valid DNS label.", "Copy the selector exactly as the sender shows it.");
        }

        var name = $"{selector}._domainkey.{domain}";
        var txt = await TxtAsync(name, ct).ConfigureAwait(false);
        if (Soft(txt.Status))
        {
            return Unchecked(DnsCheckKind.Dkim, "The DKIM record");
        }

        if (txt.Status == DnsLookupStatus.NxDomain)
        {
            return new DnsCheckResult(DnsCheckKind.Dkim, DnsCheckStatus.Fail, "No DKIM record exists at the selector name.", "Publish the DKIM TXT record the sender gives you at <selector>._domainkey.<domain>.");
        }

        var keyed = txt.Records.Select(ParseTags).Where(tags => tags.TryGetValue("v", out var v) && v.Equals("DKIM1", StringComparison.OrdinalIgnoreCase)).ToList();
        if (keyed.Count == 0)
        {
            return new DnsCheckResult(DnsCheckKind.Dkim, DnsCheckStatus.Fail, "No DKIM record (v=DKIM1) was found at the selector name.", "Publish the DKIM TXT record the sender gives you.");
        }

        if (keyed.Any(tags => tags.TryGetValue("p", out var p) && p.Length > 0))
        {
            return new DnsCheckResult(DnsCheckKind.Dkim, DnsCheckStatus.Pass, "The DKIM record has a public key.");
        }

        return new DnsCheckResult(DnsCheckKind.Dkim, DnsCheckStatus.Fail, "The DKIM record has an empty p= value, which means the key was revoked.", "Publish a new key from the sender, or generate a new one.");
    }

    private static bool IsValidSelector(string selector) =>
        selector.Length <= 100 && selector.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && !selector.StartsWith('.') && !selector.EndsWith('.');

    // ----- DMARC -----

    private async Task<DnsCheckResult> CheckDmarcAsync(string domain, MailDnsRequest request, CancellationToken ct)
    {
        var txt = await TxtAsync($"_dmarc.{domain}", ct).ConfigureAwait(false);
        if (Soft(txt.Status))
        {
            return Unchecked(DnsCheckKind.Dmarc, "The DMARC record");
        }

        const string StartFix = "Publish a TXT record at _dmarc.<domain>, for example v=DMARC1; p=none; rua=mailto:<report address>.";
        var records = txt.Status == DnsLookupStatus.Ok
            ? txt.Records.Select(ParseTags).Where(tags => tags.TryGetValue("v", out var v) && v.Equals("DMARC1", StringComparison.OrdinalIgnoreCase)).ToList()
            : [];
        if (records.Count == 0)
        {
            return new DnsCheckResult(DnsCheckKind.Dmarc, DnsCheckStatus.Fail, "No DMARC record was found.", StartFix);
        }

        if (records.Count > 1)
        {
            return new DnsCheckResult(DnsCheckKind.Dmarc, DnsCheckStatus.Fail, $"{records.Count} DMARC records were found; there must be exactly one.", "Remove the extra DMARC records.");
        }

        var tags = records[0];
        tags.TryGetValue("p", out var policy);
        switch (policy?.ToLowerInvariant())
        {
            case "quarantine" or "reject":
                return new DnsCheckResult(DnsCheckKind.Dmarc, DnsCheckStatus.Pass, $"DMARC policy is {Safe(policy)}.");
            case "none":
                break;
            default:
                return new DnsCheckResult(DnsCheckKind.Dmarc, DnsCheckStatus.Fail, "The DMARC record has no valid p= policy.", "Set p=none, then quarantine, then reject as reports come back clean.");
        }

        var rua = tags.TryGetValue("rua", out var ruaValue) ? ruaValue : string.Empty;
        var addresses = rua.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(item => item.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            .Select(item => item["mailto:".Length..].Split('!')[0])
            .ToList();
        if (addresses.Count == 0)
        {
            return new DnsCheckResult(DnsCheckKind.Dmarc, DnsCheckStatus.Warn, "DMARC is p=none and has no rua=mailto: address, so no reports arrive.", "Add rua=mailto:<report address>.");
        }

        var wanted = request.DmarcReportAddress?.Trim();
        if (!string.IsNullOrEmpty(wanted))
        {
            wanted = wanted.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? wanted["mailto:".Length..] : wanted;
            if (!addresses.Any(address => address.Equals(wanted, StringComparison.OrdinalIgnoreCase)))
            {
                return new DnsCheckResult(DnsCheckKind.Dmarc, DnsCheckStatus.Warn, "DMARC is p=none and its rua address differs from the report address you configured.", $"Set rua=mailto:{Safe(wanted)}.");
            }
        }

        return new DnsCheckResult(DnsCheckKind.Dmarc, DnsCheckStatus.Pass, "DMARC is p=none with report addresses, which is right for a new domain.", "Move to quarantine, then reject, once reports are clean.");
    }

    // ----- PTR -----

    private async Task<DnsCheckResult> CheckPtrAsync(string domain, MailDnsRequest request, CancellationToken ct)
    {
        if (!request.SelfHosted)
        {
            return PtrNotApplicable();
        }

        var ips = new List<IPAddress>();
        var unresolved = false;
        if (request.SendingIp is not null)
        {
            ips.Add(request.SendingIp);
        }
        else
        {
            unresolved = await CollectAddressesAsync(domain, ips, ct).ConfigureAwait(false);
        }

        if (ips.Count == 0)
        {
            return new DnsCheckResult(DnsCheckKind.Ptr, DnsCheckStatus.Warn, unresolved ? "The sending address could not be found (DNS lookups failed)." : "No sending address could be found for the domain, so reverse DNS was not checked.", "Enter the sending IP address, or publish an MX or address record for the domain.");
        }

        var failed = new List<string>();
        var warned = false;
        foreach (var ip in ips.Take(_maxSendingIps))
        {
            var outcome = await ConfirmAsync(ip, ct).ConfigureAwait(false);
            if (outcome == DnsCheckStatus.Fail)
            {
                failed.Add(ip.ToString());
            }
            else if (outcome == DnsCheckStatus.Warn)
            {
                warned = true;
            }
        }

        if (failed.Count > 0)
        {
            return new DnsCheckResult(DnsCheckKind.Ptr, DnsCheckStatus.Fail, $"Reverse DNS is not forward-confirmed for {string.Join(", ", failed)}.", "Ask the host provider to set a PTR record whose name resolves back to the same address.");
        }

        return warned
            ? new DnsCheckResult(DnsCheckKind.Ptr, DnsCheckStatus.Warn, "Reverse DNS could not be fully checked (a DNS lookup failed).", "Run the check again later.")
            : new DnsCheckResult(DnsCheckKind.Ptr, DnsCheckStatus.Pass, "Reverse DNS is forward-confirmed for the sending address.");
    }

    // Returns true when a lookup failed softly. MX hosts first (up to 4), then the domain's own address.
    private async Task<bool> CollectAddressesAsync(string domain, List<IPAddress> ips, CancellationToken ct)
    {
        var soft = false;
        var mx = await SafeAsync(() => resolver.MxAsync(domain, ct), ct).ConfigureAwait(false);
        soft |= Soft(mx.Status);
        foreach (var host in mx.Records.Take(MaxRecordsPerAnswer).OrderBy(record => record.Preference).Take(_maxMxHosts))
        {
            var found = await AddressesAsync(host.Host.Trim().TrimEnd('.'), ct).ConfigureAwait(false);
            soft |= Soft(found.Status);
            ips.AddRange(found.Records);
        }

        if (ips.Count == 0)
        {
            var own = await AddressesAsync(domain, ct).ConfigureAwait(false);
            soft |= Soft(own.Status);
            ips.AddRange(own.Records);
        }

        var distinct = ips.Distinct().ToList();
        ips.Clear();
        ips.AddRange(distinct);
        return soft;
    }

    private async Task<DnsCheckStatus> ConfirmAsync(IPAddress ip, CancellationToken ct)
    {
        var ptr = await SafeAsync(() => resolver.PtrAsync(ip, ct), ct).ConfigureAwait(false);
        if (Soft(ptr.Status))
        {
            return DnsCheckStatus.Warn;
        }

        var names = ptr.Records.Take(MaxRecordsPerAnswer).Take(_maxPtrNames).ToList();
        if (names.Count == 0)
        {
            return DnsCheckStatus.Fail;
        }

        var soft = false;
        foreach (var name in names)
        {
            var forward = await AddressesAsync(name.Trim().TrimEnd('.'), ct).ConfigureAwait(false);
            if (forward.Records.Contains(ip))
            {
                return DnsCheckStatus.Pass;
            }

            soft |= Soft(forward.Status);
        }

        return soft ? DnsCheckStatus.Warn : DnsCheckStatus.Fail;
    }

    // ----- Bulk sender -----

    private static DnsCheckResult CheckBulk(MailDnsRequest request)
    {
        if (request.ExpectedDailyVolume is not { } volume)
        {
            return new DnsCheckResult(DnsCheckKind.BulkSender, DnsCheckStatus.NotApplicable, "No expected daily volume was given.");
        }

        return volume > BulkSenderDailyThreshold
            ? new DnsCheckResult(DnsCheckKind.BulkSender, DnsCheckStatus.Warn, $"Over {BulkSenderDailyThreshold} messages a day counts as bulk sending at Gmail, which requires aligned SPF and DKIM, a DMARC policy and one-click unsubscribe.", "Make sure SPF, DKIM and DMARC pass before sending at this volume.")
            : new DnsCheckResult(DnsCheckKind.BulkSender, DnsCheckStatus.Pass, $"The expected volume is under {BulkSenderDailyThreshold} messages a day.");
    }

    // ----- Shared -----

    private sealed record Issue(DnsCheckStatus Status, string Detail, string? Fix);

    private static DnsCheckResult Combine(DnsCheckKind kind, List<Issue> issues, string passDetail)
    {
        if (issues.Count == 0)
        {
            return new DnsCheckResult(kind, DnsCheckStatus.Pass, passDetail);
        }

        var status = issues.Any(issue => issue.Status == DnsCheckStatus.Fail) ? DnsCheckStatus.Fail : DnsCheckStatus.Warn;
        var detail = string.Join(' ', issues.Select(issue => issue.Detail));
        var fix = string.Join(' ', issues.Select(issue => issue.Fix).Where(text => !string.IsNullOrEmpty(text)).Distinct(StringComparer.Ordinal));
        return new DnsCheckResult(kind, status, detail, fix.Length == 0 ? null : fix);
    }

    private static DnsCheckResult Unchecked(DnsCheckKind kind, string what) =>
        new(kind, DnsCheckStatus.Warn, $"{what} could not be checked (the DNS lookup failed).", "Run the check again later; DNS may be slow or not propagated yet.");

    private static bool Soft(DnsLookupStatus status) => status is DnsLookupStatus.Timeout or DnsLookupStatus.ServFail;

    private Task<DnsLookupResult<string>> TxtAsync(string name, CancellationToken ct) => SafeAsync(() => resolver.TxtAsync(name, ct), ct, MaxTxtChars);

    private Task<DnsLookupResult<IPAddress>> AddressesAsync(string name, CancellationToken ct) => SafeAsync(() => resolver.AddressesAsync(name, ct), ct);

    // A throwing resolver is a failed lookup, never an escaping exception (cancellation by the caller still propagates).
    private static async Task<DnsLookupResult<T>> SafeAsync<T>(Func<Task<DnsLookupResult<T>>> lookup, CancellationToken ct, int maxChars = 0)
    {
        try
        {
            var result = await lookup().ConfigureAwait(false);
            if (result is null || result.Status != DnsLookupStatus.Ok)
            {
                return DnsLookup.Failed<T>(result?.Status ?? DnsLookupStatus.ServFail);
            }

            IEnumerable<T> records = result.Records.Take(MaxRecordsPerAnswer);
            if (maxChars > 0)
            {
                records = records.Select(record => record is string text && text.Length > maxChars ? (T)(object)text[..maxChars] : record);
            }

            return DnsLookup.Found<T>(records.ToList());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return DnsLookup.Failed<T>(DnsLookupStatus.Timeout);
        }
#pragma warning disable CA1031 // A resolver is a pluggable seam: whatever it throws is a failed lookup, never an escape.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return DnsLookup.Failed<T>(DnsLookupStatus.ServFail);
        }
#pragma warning restore CA1031
    }

    private static Dictionary<string, string> ParseTags(string record)
    {
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in record.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
            {
                tags.TryAdd(part[..eq].Trim(), part[(eq + 1)..].Trim());
            }
        }

        return tags;
    }

    private static string? NormalizeDomain(string? domain)
    {
        var name = domain?.Trim().TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(name) || name.Length > 253)
        {
            return null;
        }

        var labels = name.Split('.');
        if (labels.Length < 2)
        {
            return null;
        }

        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-' || !label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                return null;
            }
        }

        return name;
    }

    /// <summary>Reduces DNS text to letters, digits and <c>.-_:</c> and cuts it, so it is safe to show in a message.</summary>
    public static string Safe(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(text.Length, _maxShownChars));
        foreach (var c in text)
        {
            if (builder.Length >= _maxShownChars)
            {
                break;
            }

            if (char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ':')
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}
