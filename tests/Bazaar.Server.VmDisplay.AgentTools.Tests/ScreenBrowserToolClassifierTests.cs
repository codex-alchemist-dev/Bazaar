using System.Text.Json;
using Bazaar.Server.Browser.Abstractions;
using Bazaar.Server.OriginSets;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.ToolHooks;
using Bazaar.Server.VmDisplay.Abstractions;
using Bazaar.Server.VmDisplay.Gate;

namespace Bazaar.Server.VmDisplay.AgentTools.Tests;

public class ScreenBrowserToolClassifierTests
{
    private sealed class Profiles(BrowserSessionClass? answer, bool throws = false) : IBrowserSessionClassifier
    {
        public ValueTask<BrowserSessionClass> ClassifyAsync(DisplayTarget target, CancellationToken ct) =>
            throws ? throw new InvalidOperationException("x") : ValueTask.FromResult(answer ?? BrowserSessionClass.Anonymous);
    }

    private sealed class Hosts(string? host) : IBrowserPageHostSource
    {
        public ValueTask<string?> GetHostAsync(string browserSessionId, CancellationToken cancellationToken) => ValueTask.FromResult(host);
    }

    private static HookCallContext Call(string tool, string args, Guid? agent = null) =>
        new((agent ?? Rig.Agent).ToString("D"), Guid.NewGuid(), tool, null, new PolicyDecision(PolicyOutcome.Allow, PolicyReason.Autonomous),
            JsonElement.Parse(args), new Dictionary<string, IReadOnlySet<string>>(), SessionTaint.Clean);

    private static FakeTargets WithBrowser(string? session = "b-1")
    {
        var t = new FakeTargets();
        t.Map[(Rig.Agent, AgentDisplayKind.Browser)] = Rig.Target(Rig.Agent, DisplayGuestOs.Linux, session);
        return t;
    }

    [Fact]
    public async Task A_browser_capture_that_succeeded_is_a_read_of_the_page_host_in_the_agents_own_session()
    {
        var c = new ScreenBrowserToolClassifier(WithBrowser(), new Profiles(BrowserSessionClass.Account), new Hosts("www.example.com"));
        var a = await c.ClassifyAsync(Call("screen.capture", """{"target":"browser"}"""), """{"ok":true,"status":"captured"}""", TestContext.Current.CancellationToken);
        Assert.Equal(new BrowserAction("b-1", BrowserActionKind.Read, "www.example.com", BrowserProfileClass.Account), a);
    }

    [Fact]
    public async Task A_failed_or_refused_capture_reads_nothing()
    {
        var c = new ScreenBrowserToolClassifier(WithBrowser());
        Assert.Null(await c.ClassifyAsync(Call("screen.capture", """{"target":"browser"}"""), """{"ok":false,"status":"refused"}""", TestContext.Current.CancellationToken));
        Assert.Null(await c.ClassifyAsync(Call("screen.capture", """{"target":"browser"}"""), "not json", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Browser_input_is_a_write_and_is_classified_before_the_tool_runs()
    {
        var c = new ScreenBrowserToolClassifier(WithBrowser(), null, new Hosts("shop.example.org"));
        var a = await c.ClassifyAsync(Call("screen.input", """{"target":"browser","actions":[]}"""), null, TestContext.Current.CancellationToken);
        Assert.Equal(BrowserActionKind.Write, a!.Kind);
        Assert.Equal("shop.example.org", a.Host);
        Assert.Equal(BrowserProfileClass.Anonymous, a.Profile);
    }

    [Fact]
    public async Task An_unreadable_host_or_profile_fails_toward_the_stricter_value()
    {
        var c = new ScreenBrowserToolClassifier(WithBrowser(), new Profiles(null, throws: true), new Hosts(null));
        var a = await c.ClassifyAsync(Call("screen.input", """{"target":"browser"}"""), null, TestContext.Current.CancellationToken);
        Assert.Equal(BrowserHosts.Unknown, a!.Host);
        Assert.Equal(BrowserProfileClass.Anonymous, a.Profile);
    }

    [Fact]
    public async Task A_vm_target_another_tool_or_no_browser_session_is_not_a_browser_action()
    {
        var c = new ScreenBrowserToolClassifier(WithBrowser());
        Assert.Null(await c.ClassifyAsync(Call("screen.input", """{"target":"linux"}"""), null, TestContext.Current.CancellationToken));
        Assert.Null(await c.ClassifyAsync(Call("web.fetch", """{"target":"browser"}"""), null, TestContext.Current.CancellationToken));
        Assert.Null(await new ScreenBrowserToolClassifier(WithBrowser(session: null)).ClassifyAsync(Call("screen.input", """{"target":"browser"}"""), null, TestContext.Current.CancellationToken));
        Assert.Null(await new ScreenBrowserToolClassifier(new FakeTargets()).ClassifyAsync(Call("screen.input", """{"target":"browser"}"""), null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_session_is_the_callers_own_never_a_name_taken_from_arguments()
    {
        var targets = WithBrowser();
        var c = new ScreenBrowserToolClassifier(targets);
        await c.ClassifyAsync(Call("screen.input", """{"target":"browser","session":"someone-else"}"""), null, TestContext.Current.CancellationToken);
        Assert.Equal([(Rig.Agent, AgentDisplayKind.Browser)], targets.Asked);
    }
}
