namespace Bazaar.Server.VmEgress.Tests;

public class CredentialInjectionTests
{
    private const string _secret = "s3cr3t-value";

    private sealed class FixedSource(params ResolvedInjection[] injections) : IProxyCredentialSource
    {
        public ValueTask<IReadOnlyList<ResolvedInjection>> GetInjectionsAsync(string agentId, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<ResolvedInjection>>(agentId == "agent-1" ? injections : []);
    }

    private sealed class ThrowingSource : IProxyCredentialSource
    {
        public ValueTask<IReadOnlyList<ResolvedInjection>> GetInjectionsAsync(string agentId, CancellationToken ct) => throw new InvalidOperationException("broker down");
    }

    private static ResolvedInjection Inj(InjectionShape shape, string name = "", string[]? hosts = null, string? placeholder = null, string value = _secret) =>
        new("lease-1", shape, name, hosts ?? ["api.example.com"], value, placeholder);

    private static (CredentialInjectionFilter Filter, CapturingAuditLog Audit) Filter(IProxyCredentialSource? source)
    {
        var audit = new CapturingAuditLog();
        return (new CredentialInjectionFilter(new EgressAuditor(audit, new VmEgressOptions(), TimeProvider.System), source), audit);
    }

    private static ProxyRequestContext Ctx(string host = "api.example.com", params (string, string)[] headers) =>
        new("agent-1", host, 80, "GET", "/v1", [.. headers.Select(h => new KeyValuePair<string, string>(h.Item1, h.Item2))]);

    private static string? Header(ProxyRequestContext c, string name) => c.Headers.FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

    [Fact]
    public async Task Bearer_sets_the_authorization_header_and_strips_the_callers_own()
    {
        var (filter, audit) = Filter(new FixedSource(Inj(InjectionShape.Bearer)));
        var ctx = Ctx(headers: [("authorization", "Bearer guest-guess"), ("X-Keep", "1")]);

        await filter.FilterAsync(ctx, CancellationToken.None);

        Assert.False(ctx.Rejected);
        Assert.Equal("Bearer " + _secret, Header(ctx, "Authorization"));
        Assert.Single(ctx.Headers, h => h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("1", Header(ctx, "X-Keep"));
        var row = Assert.Single(audit.OfKind(EgressAuditor.InjectKind)).Payload;
        Assert.Contains("lease-1", row, StringComparison.Ordinal);
        Assert.DoesNotContain(_secret, row, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Basic_encodes_user_and_password_and_api_key_uses_its_header()
    {
        var (basic, _) = Filter(new FixedSource(Inj(InjectionShape.Basic, value: "user:pw")));
        var (key, _) = Filter(new FixedSource(Inj(InjectionShape.ApiKeyHeader, "X-Api-Key")));
        var a = Ctx();
        var b = Ctx(headers: ("x-api-key", "guess"));

        await basic.FilterAsync(a, CancellationToken.None);
        await key.FilterAsync(b, CancellationToken.None);

        Assert.Equal("Basic " + Convert.ToBase64String("user:pw"u8.ToArray()), Header(a, "Authorization"));
        Assert.Equal(_secret, Header(b, "X-Api-Key"));
        Assert.Single(b.Headers, h => h.Key.Equals("X-Api-Key", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Cookie_replaces_only_its_own_name_and_keeps_the_rest()
    {
        var (filter, _) = Filter(new FixedSource(Inj(InjectionShape.Cookie, "sid")));
        var ctx = Ctx(headers: ("Cookie", "a=1; sid=guess; b=2"));

        await filter.FilterAsync(ctx, CancellationToken.None);

        Assert.Equal("a=1; b=2; sid=" + _secret, Header(ctx, "Cookie"));
    }

    [Fact]
    public async Task A_value_for_a_different_host_set_is_not_injected_and_the_callers_header_is_untouched()
    {
        var (filter, audit) = Filter(new FixedSource(Inj(InjectionShape.Bearer)));
        var ctx = Ctx("other.example.com", ("Authorization", "Bearer mine"));

        await filter.FilterAsync(ctx, CancellationToken.None);

        Assert.Equal("Bearer mine", Header(ctx, "Authorization"));
        Assert.DoesNotContain(ctx.Headers, h => h.Value.Contains(_secret, StringComparison.Ordinal));
        Assert.Empty(audit.OfKind(EgressAuditor.InjectKind));
    }

    [Theory]
    [InlineData("api.example.com.evil.test")]
    [InlineData("xapi.example.com")]
    [InlineData("sub.api.example.com")]
    public async Task Only_an_exact_host_matches(string host)
    {
        var (filter, _) = Filter(new FixedSource(Inj(InjectionShape.Bearer)));
        var ctx = Ctx(host);

        await filter.FilterAsync(ctx, CancellationToken.None);

        Assert.Null(Header(ctx, "Authorization"));
    }

    [Fact]
    public async Task A_placeholder_is_replaced_on_a_matching_host_and_sent_as_typed_elsewhere()
    {
        var (filter, _) = Filter(new FixedSource(Inj(InjectionShape.Bearer, placeholder: "{{TOKEN}}")));
        var match = Ctx(headers: ("Authorization", "Bearer {{TOKEN}}"));
        var other = Ctx("evil.test", ("Authorization", "Bearer {{TOKEN}}"));

        await filter.FilterAsync(match, CancellationToken.None);
        await filter.FilterAsync(other, CancellationToken.None);

        Assert.Equal("Bearer " + _secret, Header(match, "Authorization"));
        Assert.Equal("Bearer {{TOKEN}}", Header(other, "Authorization"));
    }

    [Theory]
    [InlineData("bad\r\nX-Evil: 1")]
    [InlineData("bad\nvalue")]
    [InlineData("")]
    public async Task A_value_that_could_break_the_head_refuses_the_request(string value)
    {
        var (filter, _) = Filter(new FixedSource(Inj(InjectionShape.Bearer, value: value)));
        var ctx = Ctx();

        await filter.FilterAsync(ctx, CancellationToken.None);

        Assert.True(ctx.Rejected);
    }

    [Fact]
    public async Task A_credential_source_that_fails_refuses_the_request_rather_than_sending_it_bare()
    {
        var (filter, _) = Filter(new ThrowingSource());
        var ctx = Ctx(headers: ("Authorization", "Bearer guess"));

        await filter.FilterAsync(ctx, CancellationToken.None);

        Assert.True(ctx.Rejected);
    }

    [Fact]
    public async Task With_no_source_registered_nothing_is_injected_or_stripped()
    {
        var (filter, _) = Filter(null);
        var ctx = Ctx(headers: ("Authorization", "Bearer mine"));

        await filter.FilterAsync(ctx, CancellationToken.None);

        Assert.False(ctx.Rejected);
        Assert.Equal("Bearer mine", Header(ctx, "Authorization"));
    }

    [Fact]
    public async Task Another_agents_credential_is_never_injected()
    {
        var (filter, _) = Filter(new FixedSource(Inj(InjectionShape.Bearer)));
        var ctx = new ProxyRequestContext("agent-2", "api.example.com", 80, "GET", "/", []);

        await filter.FilterAsync(ctx, CancellationToken.None);

        Assert.Empty(ctx.Headers);
    }

    [Fact]
    public void The_text_form_of_an_injection_never_shows_the_value()
    {
        Assert.DoesNotContain(_secret, Inj(InjectionShape.Bearer).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Through_the_proxy_the_upstream_sees_the_value_and_the_guest_response_never_does()
    {
        var (filter, audit) = Filter(new FixedSource(Inj(InjectionShape.Bearer, hosts: ["example.com"])));
        await using var rig = ProxyRig.Build(false, ["example.com"], r => r.Answer("example.com", ["8.8.8.8"]), filters: [filter]);
        using var client = await RawClient.ConnectAsync(rig.Endpoint);

        await client.SendAsync("GET http://example.com/v1 HTTP/1.1\r\nHost: example.com\r\nAuthorization: Bearer guess\r\n\r\n");
        var (text, _) = await client.ReadToEndAsync(TimeSpan.FromSeconds(5));

        var head = Assert.Single(rig.Upstream.Heads);
        Assert.Contains("Authorization: Bearer " + _secret, head, StringComparison.Ordinal);
        Assert.DoesNotContain("guess", head, StringComparison.Ordinal);
        Assert.DoesNotContain(_secret, text, StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Audit.Entries.Concat(audit.Entries), e => e.Payload.Contains(_secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_tunnel_never_gets_an_injection_because_the_proxy_does_not_open_tls()
    {
        var (filter, _) = Filter(new FixedSource(Inj(InjectionShape.Bearer, hosts: ["example.com"])));
        await using var rig = ProxyRig.Build(true, ["example.com"], r => r.Answer("example.com", ["8.8.8.8"]), filters: [filter]);
        using var client = await RawClient.ConnectAsync(rig.Endpoint);

        await client.SendAsync("CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\n\r\n");
        Assert.Contains("200 Connection Established", await client.ReadUntilAsync("\r\n\r\n", TimeSpan.FromSeconds(5)), StringComparison.Ordinal);
        await client.SendAsync("GET / HTTP/1.1\r\nAuthorization: Bearer mine\r\n\r\n");
        var (text, _) = await client.ReadToEndAsync(TimeSpan.FromSeconds(1));

        Assert.DoesNotContain(_secret, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task At_ten_times_the_connection_cap_every_request_gets_its_own_value_and_nothing_leaks()
    {
        var (filter, _) = Filter(new FixedSource(Inj(InjectionShape.ApiKeyHeader, "X-Key")));
        var contexts = Enumerable.Range(0, 640).Select(i => Ctx(i % 2 == 0 ? "api.example.com" : "other.example.com", ("X-Key", "guess" + i))).ToList();

        await Task.WhenAll(contexts.Select(c => Task.Run(async () => await filter.FilterAsync(c, CancellationToken.None))));

        for (var i = 0; i < contexts.Count; i++)
        {
            Assert.Equal(i % 2 == 0 ? _secret : "guess" + i, Header(contexts[i], "X-Key"));
        }
    }
}
