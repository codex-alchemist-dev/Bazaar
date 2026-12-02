using Bazaar.Server.Agents.Data;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Skimmer.Promotion;
using Bazaar.Server.Skimmer.Shadow;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Gc.Skimmer;

/// <summary>
/// The GC side of the Skimmer shadow gate (doc 13). Off until enabled, and it needs component <c>skimmer</c>. Settings under
/// <c>Bazaar:Skimmer</c>: <c>QueueDepthLimit</c> (200) and <c>BatchSize</c> (50).
/// </summary>
public sealed class GcSkimmerComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "gc-skimmer",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["skimmer", "gc"],
        SoftDependsOn: ["agent-turns", "work-life-scheduler"],
        Provides: ["skimmer:gc-source"],
        EnabledByDefault: false,
        Description: "GC side of the Skimmer Bouncer: reads new messages and records shadow decisions, and queues nothing yet. Off by default until enabled.",
        Tags: ["chat", "safety", "optional"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        var section = configuration.GetSection("Bazaar:Skimmer");
        var depth = int.TryParse(section["QueueDepthLimit"], out var d) && d >= 1 ? d : 200;
        var batch = int.TryParse(section["BatchSize"], out var b) && b >= 1 ? b : 50;
        var pending = int.TryParse(section["MaxPendingGcs"], out var p) && p >= 1 ? p : 4096;
        // The wake writer exists only when the agent inbox does; without it the Skimmer guard says "not allowed" and nothing wakes early.
        services.TryAddSingleton<IPromotionSink>(sp => sp.GetService<IInboxStore>() is { } inbox
            ? new InboxPromotionSink(inbox, sp.GetService<TimeProvider>())
            : UnavailablePromotionSink.Instance);
        // The curfew probe exists only when the schedules do; without it the Skimmer treats every agent's curfew as unknown, which blocks
        // Skimmer-started wakes unless skimmer.forced_wake_in_curfew is true.
        services.TryAddSingleton<IAgentCurfewProbe>(sp => sp.GetService<IAgentScheduleSource>() is { } schedules
            ? new ScheduleCurfewProbe(schedules, sp.GetService<TimeProvider>())
            : UnknownCurfewProbe.Instance);
        var sweep = int.TryParse(section["ForcedWakeSweepSeconds"], out var sw) && sw >= 1 ? sw : 60;
        services.AddSingleton(sp => new GcShadowConsumerOptions(sp.GetRequiredService<ShadowSettings>(), depth, batch, pending, sweep));
    }
}
