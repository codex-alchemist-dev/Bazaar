using System.Text.Json;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.ToolHooks.Tests;

internal sealed class FuncPreHook(string id, HookTier tier, Func<HookCallContext, ValueTask<HookDecision>> run) : IPreToolHook
{
    public int Calls;

    public string Id => id;

    public HookTier Tier => tier;

    public ValueTask<HookDecision> OnCallAsync(HookCallContext context, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Calls);
        return run(context);
    }
}

internal sealed class FuncPostHook(string id, HookTier tier, Func<HookResultContext, ValueTask<HookDecision>> run) : IPostToolHook
{
    public string Id => id;

    public HookTier Tier => tier;

    public ValueTask<HookDecision> OnResultAsync(HookResultContext context, CancellationToken cancellationToken) => run(context);
}

internal static class T
{
    public static readonly PolicyDecision Allow = new(PolicyOutcome.Allow, PolicyReason.Autonomous);

    public static JsonElement Json(string text) => JsonElement.Parse(text);

    public static HookCallContext Call(string tool = "gc.post", string args = """{"text":"hi"}""", PolicyDecision? policy = null, ToolCapability? cap = null, SessionTaint? taint = null) =>
        new("agent-1", Guid.NewGuid(), tool, cap, policy ?? Allow, Json(args), new Dictionary<string, IReadOnlySet<string>>(), taint ?? SessionTaint.Clean);

    public static ToolCapability Cap(string tool, CapabilityClass cls) =>
        new(tool, ToolTier.Autonomous, cls, SessionRoles.Actor | (cls == CapabilityClass.Read ? SessionRoles.Reader : SessionRoles.None));

    public static ToolHookChain Chain(
        IEnumerable<IPreToolHook>? pre = null,
        IEnumerable<IPostToolHook>? post = null,
        ToolHookConfig? config = null,
        CapabilityRegistry? caps = null,
        IEnumerable<IAgentToolHookSource>? agents = null,
        IEnumerable<HookRequirement>? requirements = null) =>
        new(pre ?? [], post ?? [], new StaticToolHookConfigSource(config ?? ToolHookConfig.Default), null, () => caps, agents, requirements);

    public static ToolHookConfig Cfg(ToolHookMode mode = ToolHookMode.Normal, string rules = "[]", int timeoutMs = 2000) =>
        new(mode, HookRule.ParseList(rules), TimeSpan.FromMilliseconds(timeoutMs));
}

internal sealed class FixedAgentSource(AgentToolHookConfig? config) : IAgentToolHookSource
{
    public ValueTask<AgentToolHookConfig?> GetAsync(string agentId, CancellationToken cancellationToken) => ValueTask.FromResult(config);
}
