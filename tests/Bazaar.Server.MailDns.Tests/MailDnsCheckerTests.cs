namespace Bazaar.Server.MailDns.Tests;

public sealed class MailDnsCheckerTests
{
    private const string _domain = "example.com";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MailDnsRequest Request(
        string? selector = null,
        string? include = null,
        string? report = null,
        bool selfHosted = false,
        int? volume = null,
        string? ip = null) =>
        new(_domain, MailDnsBackendKind.Generic, selector, include, report, selfHosted, volume, ip is null ? null : System.Net.IPAddress.Parse(ip));

    private static async Task<DnsCheckResult> Run(StubDnsResolver dns, MailDnsRequest request, DnsCheckKind kind)
    {
        var report = await new MailDnsChecker(dns).CheckAsync(request, Ct);
        Assert.Equal([DnsCheckKind.Spf, DnsCheckKind.Dkim, DnsCheckKind.Dmarc, DnsCheckKind.Ptr, DnsCheckKind.BulkSender], report.Results.Select(r => r.Kind));
        return report.Results.Single(r => r.Kind == kind);
    }

    // ----- SPF -----

    [Fact]
    public async Task Spf_one_record_ending_hardfail_with_sender_include_passes()
    {
        var dns = new StubDnsResolver().Txt(_domain, "v=spf1 include:_spf.sender.example.net -all").Txt("_spf.sender.example.net", "v=spf1 ip4:192.0.2.0/24 -all");
        Assert.Equal(DnsCheckStatus.Pass, (await Run(dns, Request(include: "_spf.sender.example.net"), DnsCheckKind.Spf)).Status);
    }

    [Fact]
    public async Task Spf_softfail_warns()
    {
        var dns = new StubDnsResolver().Txt(_domain, "v=spf1 ip4:192.0.2.1 ~all");
        Assert.Equal(DnsCheckStatus.Warn, (await Run(dns, Request(), DnsCheckKind.Spf)).Status);
    }

    [Theory]
    [InlineData("v=spf1 ip4:192.0.2.1 +all")]
    [InlineData("v=spf1 ip4:192.0.2.1 all")]
    [InlineData("v=spf1 ip4:192.0.2.1 ?all")]
    [InlineData("v=spf1 ip4:192.0.2.1")]
    public async Task Spf_open_or_missing_all_fails(string record)
    {
        var dns = new StubDnsResolver().Txt(_domain, record);
        Assert.Equal(DnsCheckStatus.Fail, (await Run(dns, Request(), DnsCheckKind.Spf)).Status);
    }

    [Fact]
    public async Task Spf_two_records_fail()
    {
        var dns = new StubDnsResolver().Txt(_domain, "v=spf1 -all", "v=spf1 ip4:192.0.2.1 -all");
        var result = await Run(dns, Request(), DnsCheckKind.Spf);
        Assert.Equal(DnsCheckStatus.Fail, result.Status);
        Assert.Contains("exactly one", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Spf_no_record_or_missing_domain_fails()
    {
        Assert.Equal(DnsCheckStatus.Fail, (await Run(new StubDnsResolver().Txt(_domain, "unrelated text"), Request(), DnsCheckKind.Spf)).Status);
        Assert.Equal(DnsCheckStatus.Fail, (await Run(new StubDnsResolver(), Request(), DnsCheckKind.Spf)).Status);
    }

    [Fact]
    public async Task Spf_more_than_ten_lookups_fails()
    {
        var dns = new StubDnsResolver().Txt(_domain, "v=spf1 " + string.Join(' ', Enumerable.Range(0, 11).Select(i => $"include:i{i}.example.net")) + " -all");
        for (var i = 0; i < 11; i++)
        {
            dns.Txt($"i{i}.example.net", "v=spf1 ip4:192.0.2.1 -all");
        }

        var result = await Run(dns, Request(), DnsCheckKind.Spf);
        Assert.Equal(DnsCheckStatus.Fail, result.Status);
        Assert.Contains("10 DNS lookups", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Spf_exactly_ten_lookups_passes()
    {
        var dns = new StubDnsResolver().Txt(_domain, "v=spf1 " + string.Join(' ', Enumerable.Range(0, 10).Select(i => $"include:i{i}.example.net")) + " -all");
        for (var i = 0; i < 10; i++)
        {
            dns.Txt($"i{i}.example.net", "v=spf1 ip4:192.0.2.1 -all");
        }

        Assert.Equal(DnsCheckStatus.Pass, (await Run(dns, Request(), DnsCheckKind.Spf)).Status);
    }

    [Fact]
    public async Task Spf_include_loop_fails_and_terminates()
    {
        var dns = new StubDnsResolver().Txt(_domain, "v=spf1 include:a.example.net -all").Txt("a.example.net", "v=spf1 include:b.example.net -all").Txt("b.example.net", "v=spf1 include:a.example.net -all");
        var result = await Run(dns, Request(), DnsCheckKind.Spf);
        Assert.Equal(DnsCheckStatus.Fail, result.Status);
        Assert.Contains("loop", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Spf_depth_over_ten_levels_fails()
    {
        var dns = new StubDnsResolver().Txt(_domain, "v=spf1 include:n1.example.net -all");
        for (var i = 1; i <= 12; i++)
        {
            dns.Txt($"n{i}.example.net", $"v=spf1 include:n{i + 1}.example.net -all");
        }

        Assert.Equal(DnsCheckStatus.Fail, (await Run(dns, Request(), DnsCheckKind.Spf)).Status);
    }

    [Fact]
    public async Task Spf_walk_stops_at_sixteen_txt_fetches()
    {
        // Redirect chains cost one lookup each but the fetch cap is 16, the lookup cap 10: use includes in a chain of fan-outs.
        var dns = new StubDnsResolver().Txt(_domain, "v=spf1 include:a0.example.net include:a1.example.net -all");
        for (var i = 0; i < 2; i++)
        {
            dns.Txt($"a{i}.example.net", "v=spf1 include:b0.example.net include:b1.example.net include:b2.example.net include:b3.example.net -all");
        }

        for (var i = 0; i < 4; i++)
        {
            dns.Txt($"b{i}.example.net", "v=spf1 ip4:192.0.2.1 -all");
        }

        await Run(dns, Request(), DnsCheckKind.Spf);
        Assert.True(dns.TxtFetches <= MailDnsChecker.MaxSpfFetches + 4, "fetches stay bounded");
    }

    [Fact]
    public async Task Spf_missing_sender_include_fails_and_extra_includes_warn()
    {
        var dns = new StubDnsResolver().Txt(_domain, "v=spf1 include:other.example.net -all").Txt("other.example.net", "v=spf1 -all");
        var result = await Run(dns, Request(include: "sender.example.net"), DnsCheckKind.Spf);
        Assert.Equal(DnsCheckStatus.Fail, result.Status);

        dns = new StubDnsResolver().Txt(_domain, "v=spf1 include:sender.example.net include:other.example.net -all").Txt("sender.example.net", "v=spf1 -all").Txt("other.example.net", "v=spf1 -all");
        Assert.Equal(DnsCheckStatus.Warn, (await Run(dns, Request(include: "sender.example.net"), DnsCheckKind.Spf)).Status);
    }

    [Fact]
    public async Task Spf_redirect_uses_target_all()
    {
        var dns = new StubDnsResolver().Txt(_domain, "v=spf1 redirect=spf.example.net").Txt("spf.example.net", "v=spf1 ip4:192.0.2.1 -all");
        Assert.Equal(DnsCheckStatus.Pass, (await Run(dns, Request(), DnsCheckKind.Spf)).Status);
    }

    [Theory]
    [InlineData(DnsLookupStatus.Timeout)]
    [InlineData(DnsLookupStatus.ServFail)]
    public async Task Spf_timeout_or_servfail_warns(DnsLookupStatus status)
    {
        var dns = new StubDnsResolver().TxtFails(_domain, status);
        Assert.Equal(DnsCheckStatus.Warn, (await Run(dns, Request(), DnsCheckKind.Spf)).Status);
    }

    // ----- DKIM -----

    [Fact]
    public async Task Dkim_without_selector_is_not_applicable()
    {
        Assert.Equal(DnsCheckStatus.NotApplicable, (await Run(new StubDnsResolver(), Request(), DnsCheckKind.Dkim)).Status);
    }

    [Fact]
    public async Task Dkim_with_key_passes()
    {
        var dns = new StubDnsResolver().Txt("sel._domainkey.example.com", "v=DKIM1; k=rsa; p=MIGfMA0GCSqGSIb3");
        Assert.Equal(DnsCheckStatus.Pass, (await Run(dns, Request(selector: "sel"), DnsCheckKind.Dkim)).Status);
    }

    [Fact]
    public async Task Dkim_empty_p_is_revoked_and_fails()
    {
        var dns = new StubDnsResolver().Txt("sel._domainkey.example.com", "v=DKIM1; p=");
        var result = await Run(dns, Request(selector: "sel"), DnsCheckKind.Dkim);
        Assert.Equal(DnsCheckStatus.Fail, result.Status);
        Assert.Contains("revoked", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dkim_missing_record_or_wrong_version_fails()
    {
        Assert.Equal(DnsCheckStatus.Fail, (await Run(new StubDnsResolver(), Request(selector: "sel"), DnsCheckKind.Dkim)).Status);
        var dns = new StubDnsResolver().Txt("sel._domainkey.example.com", "p=abc");
        Assert.Equal(DnsCheckStatus.Fail, (await Run(dns, Request(selector: "sel"), DnsCheckKind.Dkim)).Status);
    }

    [Fact]
    public async Task Dkim_bad_selector_fails_without_lookup()
    {
        var dns = new StubDnsResolver();
        Assert.Equal(DnsCheckStatus.Fail, (await Run(dns, Request(selector: "a b;c"), DnsCheckKind.Dkim)).Status);
    }

    [Fact]
    public async Task Dkim_servfail_warns()
    {
        var dns = new StubDnsResolver().TxtFails("sel._domainkey.example.com", DnsLookupStatus.ServFail);
        Assert.Equal(DnsCheckStatus.Warn, (await Run(dns, Request(selector: "sel"), DnsCheckKind.Dkim)).Status);
    }

    // ----- DMARC -----

    [Theory]
    [InlineData("v=DMARC1; p=quarantine", DnsCheckStatus.Pass)]
    [InlineData("v=DMARC1; p=reject; rua=mailto:r@example.com", DnsCheckStatus.Pass)]
    [InlineData("v=DMARC1; p=none; rua=mailto:r@example.com", DnsCheckStatus.Pass)]
    [InlineData("v=DMARC1; p=none", DnsCheckStatus.Warn)]
    [InlineData("v=DMARC1; rua=mailto:r@example.com", DnsCheckStatus.Fail)]
    [InlineData("v=DMARC1; p=bogus", DnsCheckStatus.Fail)]
    public async Task Dmarc_policy_cases(string record, DnsCheckStatus expected)
    {
        var dns = new StubDnsResolver().Txt("_dmarc.example.com", record);
        Assert.Equal(expected, (await Run(dns, Request(), DnsCheckKind.Dmarc)).Status);
    }

    [Fact]
    public async Task Dmarc_missing_or_duplicate_fails()
    {
        Assert.Equal(DnsCheckStatus.Fail, (await Run(new StubDnsResolver(), Request(), DnsCheckKind.Dmarc)).Status);
        var dns = new StubDnsResolver().Txt("_dmarc.example.com", "v=DMARC1; p=none", "v=DMARC1; p=reject");
        Assert.Equal(DnsCheckStatus.Fail, (await Run(dns, Request(), DnsCheckKind.Dmarc)).Status);
    }

    [Fact]
    public async Task Dmarc_rua_differing_from_configured_address_warns_and_matching_passes()
    {
        var dns = new StubDnsResolver().Txt("_dmarc.example.com", "v=DMARC1; p=none; rua=mailto:other@example.com");
        Assert.Equal(DnsCheckStatus.Warn, (await Run(dns, Request(report: "dmarc@example.com"), DnsCheckKind.Dmarc)).Status);
        dns = new StubDnsResolver().Txt("_dmarc.example.com", "v=DMARC1; p=none; rua=mailto:DMARC@example.com!10m");
        Assert.Equal(DnsCheckStatus.Pass, (await Run(dns, Request(report: "dmarc@example.com"), DnsCheckKind.Dmarc)).Status);
    }

    [Fact]
    public async Task Dmarc_timeout_warns()
    {
        var dns = new StubDnsResolver().TxtFails("_dmarc.example.com", DnsLookupStatus.Timeout);
        Assert.Equal(DnsCheckStatus.Warn, (await Run(dns, Request(), DnsCheckKind.Dmarc)).Status);
    }

    // ----- PTR -----

    [Fact]
    public async Task Ptr_not_applicable_when_hosted()
    {
        Assert.Equal(DnsCheckStatus.NotApplicable, (await Run(new StubDnsResolver(), Request(), DnsCheckKind.Ptr)).Status);
    }

    [Fact]
    public async Task Ptr_forward_confirmed_passes()
    {
        var dns = new StubDnsResolver().Ptr("192.0.2.10", "mail.example.com").Address("mail.example.com", "192.0.2.10");
        Assert.Equal(DnsCheckStatus.Pass, (await Run(dns, Request(selfHosted: true, ip: "192.0.2.10"), DnsCheckKind.Ptr)).Status);
    }

    [Fact]
    public async Task Ptr_not_resolving_back_fails()
    {
        var dns = new StubDnsResolver().Ptr("192.0.2.10", "mail.example.com").Address("mail.example.com", "192.0.2.99");
        Assert.Equal(DnsCheckStatus.Fail, (await Run(dns, Request(selfHosted: true, ip: "192.0.2.10"), DnsCheckKind.Ptr)).Status);
    }

    [Fact]
    public async Task Ptr_missing_fails()
    {
        Assert.Equal(DnsCheckStatus.Fail, (await Run(new StubDnsResolver(), Request(selfHosted: true, ip: "192.0.2.10"), DnsCheckKind.Ptr)).Status);
    }

    [Fact]
    public async Task Ptr_without_sending_ip_uses_mx_hosts()
    {
        var dns = new StubDnsResolver()
            .Mx(_domain, (10, "mx.example.com"))
            .Address("mx.example.com", "192.0.2.20")
            .Ptr("192.0.2.20", "mx.example.com");
        Assert.Equal(DnsCheckStatus.Pass, (await Run(dns, Request(selfHosted: true), DnsCheckKind.Ptr)).Status);
    }

    [Fact]
    public async Task Ptr_without_sending_ip_or_mx_uses_domain_address_then_warns_when_none()
    {
        var dns = new StubDnsResolver().Address(_domain, "192.0.2.30").Ptr("192.0.2.30", _domain);
        Assert.Equal(DnsCheckStatus.Pass, (await Run(dns, Request(selfHosted: true), DnsCheckKind.Ptr)).Status);
        Assert.Equal(DnsCheckStatus.Warn, (await Run(new StubDnsResolver(), Request(selfHosted: true), DnsCheckKind.Ptr)).Status);
    }

    [Fact]
    public async Task Ptr_lookup_failure_warns()
    {
        var dns = new StubDnsResolver().PtrFails("192.0.2.10", DnsLookupStatus.Timeout);
        Assert.Equal(DnsCheckStatus.Warn, (await Run(dns, Request(selfHosted: true, ip: "192.0.2.10"), DnsCheckKind.Ptr)).Status);
    }

    // ----- Bulk sender -----

    [Theory]
    [InlineData(null, DnsCheckStatus.NotApplicable)]
    [InlineData(100, DnsCheckStatus.Pass)]
    [InlineData(5000, DnsCheckStatus.Pass)]
    [InlineData(5001, DnsCheckStatus.Warn)]
    public async Task Bulk_sender_threshold(int? volume, DnsCheckStatus expected)
    {
        Assert.Equal(expected, (await Run(new StubDnsResolver(), Request(volume: volume), DnsCheckKind.BulkSender)).Status);
    }

    // ----- Robustness -----

    [Fact]
    public async Task Throwing_resolver_never_escapes()
    {
        var dns = new StubDnsResolver { ThrowOnTxt = true };
        var report = await new MailDnsChecker(dns).CheckAsync(Request(selector: "sel"), Ct);
        Assert.Equal(DnsCheckStatus.Warn, report.Results.Single(r => r.Kind == DnsCheckKind.Spf).Status);
        Assert.Equal(DnsCheckStatus.Warn, report.Results.Single(r => r.Kind == DnsCheckKind.Dkim).Status);
    }

    [Fact]
    public async Task Caller_cancellation_still_propagates()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var dns = new CancellingResolver();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new MailDnsChecker(dns).CheckAsync(Request(), cts.Token));
    }

    [Fact]
    public async Task Invalid_domain_fails_without_lookups()
    {
        var dns = new StubDnsResolver();
        var report = await new MailDnsChecker(dns).CheckAsync(new MailDnsRequest("not a domain!", MailDnsBackendKind.Generic), Ct);
        Assert.Equal(DnsCheckStatus.Fail, report.Results.Single(r => r.Kind == DnsCheckKind.Spf).Status);
        Assert.Equal(0, dns.TxtFetches);
        Assert.Equal("(invalid)", report.Domain);
    }

    [Fact]
    public async Task Dns_text_is_reduced_in_messages()
    {
        var dns = new StubDnsResolver().Txt(_domain, "v=spf1 include:evil<script>alert(1)</script>.example.net -all");
        var result = await Run(dns, Request(include: "sender.example.net"), DnsCheckKind.Spf);
        Assert.DoesNotContain('<', result.Detail);
        Assert.DoesNotContain('>', result.Detail);
        Assert.Contains("evilscriptalert1script.example.net", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Safe_keeps_only_letters_digits_and_dot_dash_underscore_colon()
    {
        Assert.Equal("a.b-c_d:e1", MailDnsChecker.Safe("a.b-c_d:e1 <>\"'&;\n‮"));
        Assert.Equal(64, MailDnsChecker.Safe(new string('a', 500)).Length);
    }

    [Fact]
    public async Task Answers_are_capped_at_thirty_two_records_and_4096_chars()
    {
        var records = Enumerable.Range(0, 40).Select(i => i == 35 ? "v=spf1 -all" : $"noise{i}").ToArray();
        var dns = new StubDnsResolver().Txt(_domain, records);
        // The SPF record sits past the 32nd entry, so it is not read.
        Assert.Equal(DnsCheckStatus.Fail, (await Run(dns, Request(), DnsCheckKind.Spf)).Status);

        var longRecord = "v=spf1 -all " + new string('x', 5000);
        dns = new StubDnsResolver().Txt(_domain, longRecord);
        Assert.Equal(DnsCheckStatus.Pass, (await Run(dns, Request(), DnsCheckKind.Spf)).Status);
    }

    [Fact]
    public void Enums_serialize_as_names()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new DnsCheckResult(DnsCheckKind.Dmarc, DnsCheckStatus.NotApplicable, "x"));
        Assert.Contains("\"Dmarc\"", json, StringComparison.Ordinal);
        Assert.Contains("\"NotApplicable\"", json, StringComparison.Ordinal);
    }

    private sealed class CancellingResolver : IDnsResolver
    {
        public Task<DnsLookupResult<string>> TxtAsync(string name, CancellationToken cancellationToken) => throw new OperationCanceledException(cancellationToken);

        public Task<DnsLookupResult<string>> PtrAsync(System.Net.IPAddress address, CancellationToken cancellationToken) => throw new OperationCanceledException(cancellationToken);

        public Task<DnsLookupResult<System.Net.IPAddress>> AddressesAsync(string name, CancellationToken cancellationToken) => throw new OperationCanceledException(cancellationToken);

        public Task<DnsLookupResult<MxRecord>> MxAsync(string name, CancellationToken cancellationToken) => throw new OperationCanceledException(cancellationToken);
    }
}
