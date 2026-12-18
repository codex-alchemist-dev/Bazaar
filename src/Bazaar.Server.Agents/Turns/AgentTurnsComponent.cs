using Bazaar.Contracts.Gateway;
using Bazaar.Degradation;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Agents.SelfContext;
using Bazaar.Server.Agents.Settings;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Agents.Turns.Start;
using Bazaar.Server.Agents.Turns.Subagents;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Gateway;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Souls;
using Bazaar.Server.Wire.Sync;
using Bazaar.Server.WorkLife;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Agents.Turns;

/// <summary>
/// The agent turn loop as a Bazaar Component (docs/design/06-agent-runtime.md, "Turn loop" and "Subagents"). It owns the context
/// assembler, tool dispatcher, turn runner and subagent runner seams in this folder.
/// </summary>
/// <remarks>
/// Registered: the option defaults (<c>TurnRunnerOptions</c>, <c>SubagentOptions</c>, <c>TurnStarterOptions</c>), the wake chain
/// depth default (<c>NoWakeChainDepthSource</c>, which never reads a depth; RyuseiFuda replaces it), the due-inbox reader, and
/// <c>TurnStarter</c>. Also the repositories, the context sources and assembler, and the production <c>ITurnRunner</c>
/// (<c>SessionRegisteringTurnRunner</c> over <c>TurnRunAdapter</c> over <c>TurnRunner</c>), and the session taint reads for
/// modules (<c>ISessionTaintReader</c> over the session taint store, and <c>AddAgentSessionTaint</c>). <c>TurnStarter</c> and
/// the runner are factories, so they are built only when something resolves them; the runner needs an <c>IModelGateway</c> and
/// the GC component at that point.
/// <para>
/// The wake loop is on by default (overnight plan item 41; <c>Enabled=false</c> turns it off). <c>AgentSchedulerOptions</c> is
/// always bound from <c>Bazaar:AgentTurns:Scheduler</c> and
/// validated here, so a bad value fails at composition. Only when <c>Enabled</c> is true are the due-agent reader, the
/// <c>IAgentScheduler</c> (<c>InboxAgentScheduler</c> unless another one is registered first) and the hosted
/// <c>AgentSchedulerService</c> registered. The hosted service resolves the scheduler when the host starts, so an enabled
/// wake loop with no <c>ITurnRunner</c> or no <c>ILoopGuard</c> stops the host at start with an error that names what is
/// missing, when <c>Enabled</c> was set explicitly. When it was left at its default, a missing runner, gateway or loop guard
/// leaves the loop idle and logs why, so a host that cannot run turns still starts. Every wake is first checked against the kill
/// switch (<c>IAgentWakeGate</c>, backed by the kill switch in <c>Bazaar.Server.AgentSafety</c>; it denies everything when none is registered) and then the loop guard.
/// </para>
/// </remarks>
public sealed class AgentTurnsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "agent-turns",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["agent-self-context", "audit", "gateway", "presence-sources", "security", "souls", "thinking-gc", "tool-hooks"],
        Provides: ["feature:agent-turns"],
        Description: "The agent turn loop: context assembly, tool dispatch, turn runner and wake scheduler.",
        SingleOwnerSeams: ["ITurnRunner", "TurnRunner"],
        Tags: ["agents"]);

    public ComponentManifest Manifest => ManifestDefinition;

    // TODO(component): the agent turn tables stay in common/0010_agent_runtime.sql until the migration namespaces move. Do not
    // add a second migration for this component here.
    /// <summary>Shortest agent lease an operator may set.</summary>
    public const int MinLeaseSeconds = 5;

    internal static TimeSpan LeaseFrom(IConfiguration configuration)
    {
        var raw = configuration["Bazaar:Turns:LeaseSeconds"];
        if (string.IsNullOrWhiteSpace(raw))
        {
            var shipped = new TurnRunnerOptions().LeaseDuration;
            // A local model on a CPU can take minutes for one call, and the lease only has to outlast the longest single call (doc 05, "Local runtime source").
            // With the source on and no operator value, the lease is the call limit (at most the 10 minute resilience floor) plus a minute. Read from configuration only,
            // so this module does not depend on the provider module. A value the operator sets is never changed.
            if (bool.TryParse(configuration["Bazaar:Gateway:LocalRuntime:Enabled"], out var localOn) && localOn)
            {
                var call = int.TryParse(configuration["Bazaar:Gateway:LocalRuntime:TimeoutSeconds"], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var configured) && configured is >= 1 and <= 3600
                    ? configured
                    : 900;
                var derived = TimeSpan.FromSeconds(Math.Min(call, 600) + 60);
                return derived > shipped ? derived : shipped;
            }

            return shipped;
        }

        if (!int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var seconds) || seconds < MinLeaseSeconds)
        {
            throw new InvalidOperationException($"Bazaar:Turns:LeaseSeconds must be a whole number of at least {MinLeaseSeconds} (got '{raw}').");
        }

        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>The configuration section for parallel tools: <c>Coding:Harness:ToolResults:MaxParallel</c> and <c>RepeatNudgeAt</c>.</summary>
    public const string ToolResultsSection = "Coding:Harness:ToolResults";

    /// <summary>The configuration section for compaction: <c>ContextWindowTokens</c>, <c>ReservedOutputTokens</c>, <c>SafetyMarginTokens</c>, <c>TriggerFraction</c>, <c>KeepRecentFraction</c>.</summary>
    public const string CompactionSection = "Coding:Harness:Compaction";

    /// <summary>Reads the pipeline numbers. An unset key keeps the shipped default; a value that cannot work throws at startup.</summary>
    internal static ToolResultPipelineOptions ToolResultsFrom(IConfiguration configuration)
    {
        var d = new ToolResultPipelineOptions();
        var options = new ToolResultPipelineOptions
        {
            MaxParallel = Int(configuration, $"{ToolResultsSection}:MaxParallel", d.MaxParallel),
            RepeatNudgeAt = Int(configuration, $"{ToolResultsSection}:RepeatNudgeAt", d.RepeatNudgeAt),
            ContextWindowTokens = Int(configuration, $"{CompactionSection}:ContextWindowTokens", d.ContextWindowTokens),
            ReservedOutputTokens = Int(configuration, $"{CompactionSection}:ReservedOutputTokens", d.ReservedOutputTokens),
            SafetyMarginTokens = Int(configuration, $"{CompactionSection}:SafetyMarginTokens", d.SafetyMarginTokens),
            TriggerFraction = Double(configuration, $"{CompactionSection}:TriggerFraction", d.TriggerFraction),
            KeepRecentFraction = Double(configuration, $"{CompactionSection}:KeepRecentFraction", d.KeepRecentFraction),
        };
        options.Validate();
        return options;
    }

    /// <summary>Reads the dispatcher options: <c>Bazaar:AgentTurns:Tools:ToolCallTimeout</c> (a time span, or <c>-00:00:00.001</c> for none). An unset key keeps the default; a zero or negative value other than "none" throws at startup.</summary>
    internal static ToolDispatcherOptions ToolDispatcherFrom(IConfiguration configuration)
    {
        var timeout = configuration.GetSection(ToolDispatcherOptions.SectionName).GetValue<TimeSpan?>("ToolCallTimeout") ?? ToolDispatcherOptions.Default.ToolCallTimeout;
        if (timeout != Timeout.InfiniteTimeSpan && timeout <= TimeSpan.Zero)
        {
            throw new InvalidOperationException($"{ToolDispatcherOptions.SectionName}:ToolCallTimeout must be positive (or -00:00:00.001 for no limit).");
        }

        return new ToolDispatcherOptions { ToolCallTimeout = timeout };
    }

    private static int Int(IConfiguration configuration, string key, int fallback)
    {
        var raw = configuration[key];
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;
        return int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new InvalidOperationException($"{key} must be a whole number (got '{raw}').");
    }

    private static double Double(IConfiguration configuration, string key, double fallback)
    {
        var raw = configuration[key];
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;
        return double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new InvalidOperationException($"{key} must be a number (got '{raw}').");
    }

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, AgentRuntimeSettingContribution>());
        // Bazaar:Turns:LeaseSeconds is the agent lease length (doc 06, "Concurrency and recovery"): how long a dead holder's lease stands before
        // recovery may take it. The runner renews it before every model and tool call, so it only has to outlast the longest single call.
        // The tool-result pipeline numbers come from Coding:Harness:ToolResults:* and Coding:Harness:Compaction:* (doc 17). The tools that
        // may run in parallel are the registrations that declare ConcurrencySafe, so a tool is parallel only if its own component said so.
        var pipeline = ToolResultsFrom(configuration);
        var lease = LeaseFrom(configuration);
        var meter = configuration.GetValue<bool?>("Bazaar:AgentTurns:Meter") ?? true;
        services.TryAddSingleton(sp => new TurnRunnerOptions
        {
            Meter = meter,
            LeaseDuration = lease,
            ToolResults = pipeline,
            ConcurrencySafeTools = sp.GetServices<ToolRegistration>().Where(r => r.ConcurrencySafe).Select(r => r.Name).ToArray(),
        });
        services.TryAddSingleton(new SubagentOptions());

        // The tool registry is built from every ToolRegistration a component adds. With none registered it is empty, so
        // no tool is offered to a model until its component is enabled and configured (doc 38, Settings).
        services.TryAddSingleton<IToolRegistry>(sp => new ToolRegistry(
            sp.GetServices<ToolRegistration>().Select(registration => (registration.Name, registration.Tool))));

        // Policy for tool calls (doc 15). Fail closed: a tool with no capability is denied, and each component's capabilities
        // are the only ones that exist. Quotas are in memory, so a restart resets them; that is the documented default.
        services.TryAddSingleton<IRateBucketStore, InMemoryRateBucketStore>();
        services.TryAddSingleton(PolicyOptions.Default);
        services.TryAddSingleton(sp => CapabilityRegistry.Create(sp.GetServices<ToolCapability>()));

        // The dispatcher is the only path a tool call takes: registry, policy, taint, crash markers and audit, in that order.
        services.TryAddSingletonOrUnavailable<IToolDispatcher>(
            "agent-turns",
            "tool-dispatch",
            [typeof(IToolPolicyEngine), typeof(IAuditLog)],
            sp => new ToolDispatcher(
            sp.GetRequiredService<IToolRegistry>(),
            sp.GetRequiredService<IToolPolicyEngine>(),
            sp.GetRequiredService<ISessionTaintStore>(),
            sp.GetRequiredService<IInFlightCallStore>(),
            sp.GetRequiredService<IAuditLog>(),
            sp.GetRequiredService<TimeProvider>(),
            options: ToolDispatcherFrom(configuration),
            taintListeners: sp.GetServices<ITaintRaisedListener>(),
            logger: sp.GetService<ILogger<ToolDispatcher>>(),
            // Optional (doc 80 section 6.4a): with the tool-hooks module loaded, its chain runs around every call.
            hooks: sp.GetService<Bazaar.Server.ToolHooks.IToolHookChain>(),
            // Feeds the repeat-call guard and clears ping-pong on a tool result (doc 06 "Loop guards"); a trip is recorded when the loop-guard module is loaded.
            loopGuard: sp.GetService<ILoopGuard>(),
            loopTrips: sp.GetService<Bazaar.LoopGuard.Abstractions.ILoopTripHandler>(),
            // Optional (doc 15 "Approval flow"): with an approval store bound, an owner-approved Tier 2 call runs and an unapproved one files a request.
            grants: sp.GetService<Bazaar.Server.Security.Approvals.IApprovalStore>() is null ? null : sp.GetService<Bazaar.Server.Security.Approvals.IToolGrantBroker>()),
            part => new UnavailableAgentTurns(part));
        // Modules read session taint through Security.Abstractions (doc 15, "Reads for modules"): the store is the per-session
        // reader, and the directory the runner below registers each run in feeds the per-agent reader.
        services.TryAddSingleton<ISessionTaintReader>(sp => sp.GetRequiredService<ISessionTaintStore>());
        // The session taint store and the crash markers (turns_inflight/0001) come from the Postgres provider (AddBazaarAgentsPostgres).
        services.TryAddSingleton(new TurnStarterOptions());
        // The owner sets each agent's harness profile as an agent-scoped setting (doc 06 "Harness profiles", item 2).
        services.TryAddSingleton<IHarnessProfileSource>(sp => sp.GetService<ISettingStore>() is { } store
            ? new SettingsHarnessProfileSource(store)
            : new FixedHarnessProfileSource());
        services.TryAddSingleton<IWakeChainDepthSource, NoWakeChainDepthSource>();
        services.TryAddSingleton<IDueInboxReader>(sp => new InboxDueReader(sp.GetRequiredService<IInboxStore>()));
        services.TryAddSingleton(sp => new TurnStarter(
            sp.GetRequiredService<IDueInboxReader>(),
            sp.GetRequiredService<IWakeChainDepthSource>(),
            sp.GetRequiredService<ITurnRunner>(),
            sp.GetRequiredService<TurnStarterOptions>(),
            sp.GetServices<ITaskSessionHook>(),
            sp.GetService<IActiveTaskSource>(),
            sp.GetService<IHarnessProfileSource>()));
        // Ends task sessions for the Ryusei card transition (ITaskSessionHook). No hook is registered by default, so this is a no-op.
        services.TryAddSingleton(sp => new TaskSessionEnder(sp.GetServices<ITaskSessionHook>()));
        // The agent, lease, inbox, turn and turn step stores (IAgentStore, ILeaseStore, IInboxStore, ITurnStore, ITurnStepStore)
        // come from the Postgres provider (AddBazaarAgentsPostgres).

        // Context (doc 06 "Context assembly"). Sources run in this order: the charter, then the GC backread and trigger.
        // The GC source needs the GC component (IGcAgentContextReader, IGcReadAccess) and resolves only when a turn is assembled.
        // The charter source comes from the Souls component (VaultSoulCharterSource); a host without Souls gets an empty charter source and the part is reported unavailable.
        services.AddDegradationNeed("agent-turns", "charter-context", typeof(ISoulCharterSource));
        services.AddSingleton<IContextSource>(sp => sp.GetOptional<ISoulCharterSource>("agent-turns", "charter-context") is { } charter
            ? new SoulContextSource(charter)
            : new EmptyContextSource());
        // The permission snapshot (doc 17). Its source is registered by the coding-permissions component; without one, nothing is appended.
        services.AddSingleton<IContextSource>(sp => new PermissionSnapshotContextSource(sp.GetService<IPermissionSnapshotSource>()));
        services.TryAddSingleton(ContextBudget.Defaults);
        services.TryAddSingleton<ITurnContextAssembler>(sp => new TurnContextAssembler(
            sp.GetServices<IContextSource>(),
            sp.GetRequiredService<ContextBudget>()));

        // The same runner is also the resume port (ITurnResumer): the interrupt gate re-enters a suspended turn through it.
        services.TryAddSingleton<ITurnResumer>(sp => sp.GetRequiredService<TurnRunner>());

        // The production turn runner (doc 06 WP5). It is built only when something resolves ITurnRunner. The wake loop (#442)
        // is off by default and is the only thing that resolves it, so no turn starts unless the operator turns it on. The route is the model route every turn
        // uses; the operator sets Bazaar:Turns:Route, and the default is the Haiku 5.5 model id.
        // Tool calls the model makes go through the same dispatcher as every other tool call (grants, taint, audit).
        services.TryAddSingleton(sp => new TurnRunner(
            sp.GetRequiredService<ILeaseStore>(),
            sp.GetRequiredService<IInboxStore>(),
            sp.GetRequiredService<ITurnStore>(),
            sp.GetRequiredService<ITurnStepStore>(),
            sp.GetRequiredService<IModelGateway>(),
            sp.GetRequiredService<ITurnContextAssembler>(),
            sp.GetRequiredService<IToolDispatcher>(),
            // Every reply goes through the GC post sink, so mention parsing and loop guards apply (doc 06, "Turn loop" step 5).
            sp.GetRequiredService<IAgentPostSink>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetRequiredService<TurnRunnerOptions>() with
            {
                // Every tool definition a component added. A turn is offered only the ones its allowlist names.
                ToolCatalogue = ToolCatalogue.Build(sp.GetServices<ModelToolDefinition>(), sp.GetRequiredService<IToolRegistry>()),
            },
            sp.GetService<IRunningTurnRegistrar>(),
            ActivityReporter(sp),
            // Optional: with the Thinking GC module loaded, reasoning and steps go to the agent's Thinking GC (doc 01).
            sp.GetService<Bazaar.Server.ThinkingGc.IThinkingRecorder>(),
            // A wake with no trigger GC (a card assignment) is answered where the component that owns it says.
            sp.GetServices<ITurnReplyTarget>(),
            // The kill switch (doc 15): checked before each model call and before the reply is posted. Fails closed when none is composed.
            sp.GetRequiredService<IAgentWakeGate>(),
            // The operator's reply cap (doc 06 runtime.turn_post_max_bytes). Without a settings store the runner's default applies.
            sp.GetService<ISettingStore>() is { } settingStore ? new SettingsTurnPostLimitSource(settingStore) : null,
            sp.GetService<ILogger<TurnRunner>>(),
            sp.GetService<ITurnInterruptGate>(),
            // Optional and absent in production: only the conformance kit composes a fault injector (doc 06, "Stateless-resume conformance").
            sp.GetService<ITurnFaultInjector>(),
            // A turn that cannot be resumed is noticed in its GC when there is a GC log; a host may compose its own sink.
            sp.GetService<ITurnNoticeSink>() ?? (sp.GetService<Bazaar.Server.Gc.Write.IGcLogWriter>() is { } gcWriter ? new Posting.GcTurnNoticeSink(gcWriter) : null),
            // The agent's token quota (doc 48 section 11): the agent safety module answers it. Absent without that module, and then no quota applies.
            sp.GetService<ITurnTokenBudget>(),
            // The editable working context (module agent-self-context). Absent without it, and then a turn behaves as before.
            sp.GetService<ISelfContextHost>()));
        // Every run, a subagent child included, is registered in the agent session directory for as long as it runs. This is the
        // only turn runner: the wake loop, the turn starter and subagents all resolve ITurnRunner.
        // The turn runner needs the gateway and the session registrar. It is built only when the wake loop resolves it, so a host without
        // them starts and shows agent-turns:turn-runner as degraded; the single-owner seam allows no second ITurnRunner as a stand-in.
        services.AddDegradationNeed("agent-turns", "turn-runner", typeof(IModelGateway), typeof(IAgentSessionRegistrar));
        services.TryAddSingleton<ITurnRunner>(sp => new SessionRegisteringTurnRunner(
            sp.GetRequiredService<TurnRunner>(),
            sp.GetRequiredService<IAgentSessionRegistrar>()));

        AddLoopGuard(services);
        AddScheduler(services, configuration);
    }

    /// <summary>
    /// Binds the loop guard limits (<see cref="LoopGuardOptions.SectionName"/>) and registers the in-memory guard the wake loop and the GC post
    /// sink check (doc 06, doc 13). Invalid limits fail when the guard is first resolved. TryAdd, so a host-supplied guard wins.
    /// </summary>
    private static void AddLoopGuard(IServiceCollection services)
    {
        services.AddOptions<LoopGuardOptions>()
            .BindConfiguration(LoopGuardOptions.SectionName)
            .Validate(options =>
            {
                try
                {
                    options.Validate();
                    return true;
                }
                catch (ArgumentException)
                {
                    return false;
                }
            }, "Loop guard limits are invalid.");
        services.TryAddSingleton<ILoopGuard>(sp => new LoopGuardFacade(
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<LoopGuardOptions>>().Value));
        // A person's message in a GC resets that thread's counts. Without this the "agent messages since a human" count only goes up.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Bazaar.Server.Gc.Mentions.IGcHumanMessageObserver, LoopGuardHumanMessageObserver>());
    }

    /// <summary>Reports turn activity to the presence port when a presence module registered one; null otherwise.</summary>
    private static TurnActivityReporter? ActivityReporter(IServiceProvider sp) =>
        sp.GetService<Bazaar.Server.Presence.Sources.Abstractions.ITurnActivitySink>() is { } sink
            ? new TurnActivityReporter(sink, sp.GetService<TimeProvider>(), sp.GetService<ILoggerFactory>()?.CreateLogger<TurnRunner>(),
                sp.GetService<Bazaar.Server.Presence.Sources.Abstractions.IGcKindLookup>(),
                sp.GetService<Bazaar.Server.Presence.Sources.Abstractions.IAgentProjectLookup>())
            : null;

    /// <summary>Binds the wake loop options and, only when the loop is enabled, registers the scheduler and its hosted service.</summary>
    private static void AddScheduler(IServiceCollection services, IConfiguration configuration)
    {
        var options = new AgentSchedulerOptions();
        configuration.GetSection(AgentSchedulerOptions.SectionName).Bind(options);
        options.Validate();
        services.TryAddSingleton(options);

        if (!options.Enabled)
        {
            // Off on purpose: the operator set it, so say so once at start.
            services.AddHostedService(sp => new WakeLoopStateLogger(sp.GetRequiredService<ILogger<WakeLoopStateLogger>>(), enabled: false));
            return;
        }

        var enabledByDefault = configuration.GetSection(AgentSchedulerOptions.SectionName)["Enabled"] is null;
        services.AddHostedService(sp => new WakeLoopStateLogger(sp.GetRequiredService<ILogger<WakeLoopStateLogger>>(), enabled: true, enabledByDefault));
        // Fail closed until a kill-switch-backed gate is registered (Bazaar.Server.AgentSafety registers one over KillSwitchEngine).
        services.TryAddSingleton<IAgentWakeGate, DenyAllWakeGate>();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IDueAgentReader>(sp => new InboxDueAgentReader(sp.GetRequiredService<IInboxStore>()));
        // IAgentToolGrants comes from the Postgres provider (AddBazaarAgentsPostgres).
        services.TryAddSingleton<IAgentScheduler>(sp =>
        {
            if (!enabledByDefault)
                return BuildInboxScheduler(sp);

            // Default-on path: a host that cannot run turns stays idle and says why; it does not fail to start.
            try
            {
                return BuildInboxScheduler(sp);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                WakeLoopStateLogger.LogIdle(sp.GetRequiredService<ILogger<WakeLoopStateLogger>>(), ex, ex.Message);
                return new IdleAgentScheduler();
            }
        });
        services.AddHostedService<AgentSchedulerService>();
    }

    private static InboxAgentScheduler BuildInboxScheduler(IServiceProvider sp)
    {
        if (sp.GetService<ITurnRunner>() is null)
            throw new InvalidOperationException(
                $"{AgentSchedulerOptions.SectionName}:Enabled is true, but no ITurnRunner is registered. " +
                "The wake loop cannot start turns without a turn runner. Register one or switch the wake loop off.");
        var guard = sp.GetService<ILoopGuard>() ?? throw new InvalidOperationException(
            $"{AgentSchedulerOptions.SectionName}:Enabled is true, but no ILoopGuard is registered. " +
            "The wake loop does not wake agents without a loop guard.");

        return new InboxAgentScheduler(
            sp.GetRequiredService<IDueAgentReader>(),
            sp.GetRequiredService<TurnStarter>(),
            guard,
            sp.GetRequiredService<IAgentToolGrants>(),
            sp.GetRequiredService<AgentSchedulerOptions>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<InboxAgentScheduler>>(),
            sp.GetRequiredService<IAgentWakeGate>(),
            // Present only when the work-life Postgres provider is composed; without it every agent counts as available (doc 09).
            sp.GetService<IAgentAvailabilityReader>(),
            // Module gates (the Constitution acknowledgement, doc 24): none registered means no extra check.
            sp.GetServices<IAsyncAgentWakeGate>(),
            // Records a wake trip (guard_event, Psych Ward) when the loop-guard module is loaded; without it the hold still happens.
            sp.GetService<Bazaar.LoopGuard.Abstractions.ILoopTripHandler>(),
            sp.GetService<IAgentLastGcSource>());
    }

    /// <summary>The gate used when no kill switch is composed: nothing wakes.</summary>
    private sealed class DenyAllWakeGate : IAgentWakeGate
    {
        public WakeGateDecision Check(Guid agentId) => WakeGateDecision.Deny("No kill switch is registered, so no agent is woken.");
    }

    /// <summary>A scheduler that wakes nothing. Stands in on the default-on path when the host cannot run turns.</summary>
    private sealed class IdleAgentScheduler : IAgentScheduler
    {
        public Task<AgentSchedulerPass> RunOnceAsync(CancellationToken ct) => Task.FromResult(AgentSchedulerPass.Empty);
    }
}

/// <summary>The stand-in while the security or audit services are missing: a tool call fails closed with <see cref="PartUnavailableException"/>.</summary>
internal sealed class UnavailableAgentTurns(DegradedPart part) : IToolDispatcher
{
    public Task<ToolDispatchResult> InvokeAsync(ToolDispatchRequest request, CancellationToken cancellationToken) =>
        Task.FromException<ToolDispatchResult>(new PartUnavailableException(part));
}

/// <summary>A context source with nothing in it, used while the Souls module is missing.</summary>
internal sealed class EmptyContextSource : IContextSource
{
    public int Order => ContextSourceOrder.Charter;

    public Task<IReadOnlyList<ContextSourceItem>> ReadAsync(TurnContextRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ContextSourceItem>>([]);
}
