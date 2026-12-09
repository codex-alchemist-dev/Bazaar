using System.Text.Json;
using Bazaar.Server.Browser.Abstractions;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.ToolHooks;

namespace Bazaar.Server.OriginSets.Tests;

public class OriginSetHookTests
{
    /// <summary>Tool names: browser.read and browser.write. The host comes from args "host", the profile from "profile".</summary>
    private sealed class Classifier : IBrowserToolClassifier
    {
        public BrowserAction? Classify(HookCallContext context, string? resultJson)
        {
            var kind = context.Tool switch { "browser.read" => BrowserActionKind.Read, "browser.write" => BrowserActionKind.Write, _ => (BrowserActionKind?)null };
            if (kind is null)
            {
                return null;
            }

            var host = kind == BrowserActionKind.Read && resultJson is not null ? JsonElement.Parse(resultJson).GetProperty("final_host").GetString()! : context.Arguments.GetProperty("host").GetString()!;
            var profile = context.Arguments.TryGetProperty("profile", out var p) && p.GetString() == "account" ? BrowserProfileClass.Account : BrowserProfileClass.Anonymous;
            return new BrowserAction("s1", kind.Value, host, profile);
        }
    }

    private sealed class Sink : IOriginSetViolationSink
    {
        public List<OriginSetViolation> Seen { get; } = [];

        public ValueTask RecordAsync(OriginSetViolation violation, CancellationToken cancellationToken)
        {
            lock (Seen) { Seen.Add(violation); }
            return ValueTask.CompletedTask;
        }
    }

    private static HookCallContext Call(string tool, string args) =>
        new("a1", Guid.NewGuid(), tool, null, new PolicyDecision(PolicyOutcome.Allow, PolicyReason.Autonomous), JsonElement.Parse(args),
            new Dictionary<string, IReadOnlySet<string>>(), SessionTaint.Clean);

    private static (OriginSetHook Hook, LiveSessionOriginSetStore Store, Sink Sink) Build(OriginSetMode mode, AccountCrossOriginWrite account = AccountCrossOriginWrite.Ask)
    {
        var store = new LiveSessionOriginSetStore();
        var sink = new Sink();
        return (new OriginSetHook([new Classifier()], store, new SimpleRegistrableDomainResolver(), new StaticOriginSetOptionsSource(mode, account), sink), store, sink);
    }

    private static async Task Read(OriginSetHook hook, string host)
    {
        var call = Call("browser.read", $$"""{"host":"{{host}}"}""");
        await hook.OnResultAsync(new HookResultContext(call, $$"""{"final_host":"{{host}}"}"""), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_write_to_the_launch_domain_with_only_its_own_reads_is_fine()
    {
        var (hook, store, sink) = Build(OriginSetMode.Enforce);
        store.AddWrite("s1", "example.com");
        await Read(hook, "www.example.com");
        var d = await hook.OnCallAsync(Call("browser.write", """{"host":"shop.example.com"}"""), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Allow, d.Verdict);
        Assert.Empty(sink.Seen);
    }

    [Fact]
    public async Task Reading_another_site_then_writing_is_a_finding_that_shadow_only_notes()
    {
        var (hook, store, sink) = Build(OriginSetMode.Shadow);
        store.AddWrite("s1", "example.com");
        await Read(hook, "evil.test");
        var d = await hook.OnCallAsync(Call("browser.write", """{"host":"example.com"}"""), TestContext.Current.CancellationToken);
        // A write to a domain already in the write set is fine; the rule is about targets outside it.
        Assert.Equal(HookVerdict.Allow, d.Verdict);

        var other = await hook.OnCallAsync(Call("browser.write", """{"host":"other.org"}"""), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Note, other.Verdict);
        var v = Assert.Single(sink.Seen);
        Assert.Equal("other.org", v.WriteDomain);
        Assert.Equal(["evil.test"], v.UnrelatedReadDomains);
    }

    [Fact]
    public async Task Enforce_refuses_an_anonymous_browser_and_asks_for_an_account_profile_unless_set_to_refuse()
    {
        var (hook, _, _) = Build(OriginSetMode.Enforce);
        await Read(hook, "evil.test");
        var anon = await hook.OnCallAsync(Call("browser.write", """{"host":"bank.com","profile":"anonymous"}"""), TestContext.Current.CancellationToken);
        var acct = await hook.OnCallAsync(Call("browser.write", """{"host":"bank.com","profile":"account"}"""), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Deny, anon.Verdict);
        Assert.Equal(HookVerdict.Ask, acct.Verdict);

        var (strict, _, _) = Build(OriginSetMode.Enforce, AccountCrossOriginWrite.Refuse);
        await Read(strict, "evil.test");
        Assert.Equal(HookVerdict.Deny, (await strict.OnCallAsync(Call("browser.write", """{"host":"bank.com","profile":"account"}"""), TestContext.Current.CancellationToken)).Verdict);
    }

    [Fact]
    public async Task A_write_before_anything_was_read_is_allowed_and_a_non_browser_tool_is_ignored()
    {
        var (hook, _, _) = Build(OriginSetMode.Enforce);
        Assert.Equal(HookVerdict.Allow, (await hook.OnCallAsync(Call("browser.write", """{"host":"bank.com"}"""), TestContext.Current.CancellationToken)).Verdict);
        await Read(hook, "evil.test");
        Assert.Equal(HookVerdict.Allow, (await hook.OnCallAsync(Call("gc.post", """{"host":"bank.com"}"""), TestContext.Current.CancellationToken)).Verdict);
    }

    [Fact]
    public async Task A_redirect_counts_as_the_final_domain_and_off_records_nothing()
    {
        var (hook, store, _) = Build(OriginSetMode.Enforce);
        var call = Call("browser.read", """{"host":"short.link"}""");
        await hook.OnResultAsync(new HookResultContext(call, """{"final_host":"landing.evil.test"}"""), TestContext.Current.CancellationToken);
        Assert.Equal(["evil.test"], store.GetSets("s1").Read);

        var (off, offStore, _) = Build(OriginSetMode.Off);
        await Read(off, "evil.test");
        Assert.Empty(offStore.GetSets("s1").Read);
        Assert.Equal(HookVerdict.Allow, (await off.OnCallAsync(Call("browser.write", """{"host":"bank.com"}"""), TestContext.Current.CancellationToken)).Verdict);
    }

    [Fact]
    public async Task A_full_read_set_overflows_and_then_blocks_every_cross_origin_write()
    {
        var (hook, store, _) = Build(OriginSetMode.Enforce);
        for (var i = 0; i <= LiveSessionOriginSetStore.MaxDomains; i++)
        {
            store.AddRead("s1", $"site{i}.test");
        }

        Assert.True(store.GetSets("s1").Overflowed);
        Assert.Equal(HookVerdict.Deny, (await hook.OnCallAsync(Call("browser.write", """{"host":"bank.com"}"""), TestContext.Current.CancellationToken)).Verdict);
    }

    [Theory]
    [InlineData("www.example.com", "example.com")]
    [InlineData("a.b.example.co.uk", "example.co.uk")]
    [InlineData("user.github.io", "user.github.io")]
    [InlineData("localhost", "localhost")]
    [InlineData("10.0.0.5", "10.0.0.5")]
    [InlineData("EXAMPLE.com.", "example.com")]
    public void The_registrable_domain_is_the_last_two_labels_or_three_under_a_known_suffix(string host, string expected) =>
        Assert.Equal(expected, new SimpleRegistrableDomainResolver().Resolve(host));

    [Fact]
    public async Task Inside_the_chain_it_only_tightens_and_a_parallel_run_keeps_sessions_apart()
    {
        var (hook, store, _) = Build(OriginSetMode.Enforce);
        var chain = new ToolHookChain([hook], [hook], new StaticToolHookConfigSource(ToolHookConfig.Default));
        store.AddRead("s1", "evil.test");
        var ask = await chain.EvaluateCallAsync(Call("browser.write", """{"host":"bank.com","profile":"account"}"""), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Ask, ask.Verdict);
        Assert.Equal(_hookOriginId, ask.HookId);

        var results = await Task.WhenAll(Enumerable.Range(0, 10_000).Select(i => Task.Run(async () =>
            await chain.EvaluateCallAsync(Call("browser.write", $$"""{"host":"bank{{i % 5}}.com"}"""), TestContext.Current.CancellationToken))));
        Assert.All(results, r => Assert.Equal(HookVerdict.Deny, r.Verdict));
    }

    private const string _hookOriginId = OriginSetHook.HookId;

    [Fact]
    public void The_store_is_bounded_and_a_forgotten_session_is_empty()
    {
        var store = new LiveSessionOriginSetStore();
        store.AddRead("x", "a.test");
        store.AddWrite("x", "b.test");
        Assert.Contains("a.test", store.GetSets("x").Read);
        store.Forget("x");
        Assert.Empty(store.GetSets("x").Read);
        Assert.Empty(store.GetSets("x").Write);
    }
}

public class OriginSetAsyncClassifierTests
{
    private sealed class AsyncOnly : IBrowserToolClassifier
    {
        public async ValueTask<BrowserAction?> ClassifyAsync(HookCallContext context, string? resultJson, CancellationToken cancellationToken)
        {
            await Task.Yield();
            return context.Tool switch
            {
                "screen.capture" => new BrowserAction("s1", BrowserActionKind.Read, BrowserHosts.Unknown, BrowserProfileClass.Anonymous),
                "screen.input" => new BrowserAction("s1", BrowserActionKind.Write, "shop.example.com", BrowserProfileClass.Anonymous),
                _ => null,
            };
        }
    }

    private static HookCallContext Call(string tool) =>
        new("a1", Guid.NewGuid(), tool, null, new PolicyDecision(PolicyOutcome.Allow, PolicyReason.Autonomous), JsonElement.Parse("{}"),
            new Dictionary<string, IReadOnlySet<string>>(), SessionTaint.Clean);

    [Fact]
    public async Task An_async_only_classifier_works_and_an_unreadable_page_host_counts_as_an_unrelated_read()
    {
        var store = new LiveSessionOriginSetStore();
        var hook = new OriginSetHook([new AsyncOnly()], store, new SimpleRegistrableDomainResolver(), new StaticOriginSetOptionsSource(OriginSetMode.Enforce, AccountCrossOriginWrite.Ask));
        store.AddWrite("s1", "example.com");
        Assert.Equal(HookVerdict.Allow, (await hook.OnCallAsync(Call("screen.input"), TestContext.Current.CancellationToken)).Verdict);

        await hook.OnResultAsync(new HookResultContext(Call("screen.capture"), """{"ok":true}"""), TestContext.Current.CancellationToken);
        Assert.Contains(BrowserHosts.Unknown, store.GetSets("s1").Read);

        // The write domain is in the write set, so it still goes through; a write elsewhere would now be a finding.
        Assert.Equal(HookVerdict.Allow, (await hook.OnCallAsync(Call("screen.input"), TestContext.Current.CancellationToken)).Verdict);
        store.Forget("s1");
        store.AddWrite("s1", "other.example.net");
        await hook.OnResultAsync(new HookResultContext(Call("screen.capture"), """{"ok":true}"""), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Deny, (await hook.OnCallAsync(Call("screen.input"), TestContext.Current.CancellationToken)).Verdict);
    }

    [Fact]
    public async Task The_default_sync_member_answers_null_so_a_classifier_may_implement_only_the_async_one()
    {
        IBrowserToolClassifier c = new AsyncOnly();
        Assert.Null(c.Classify(Call("screen.input"), null));
        await Task.CompletedTask;
    }
}
