using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.WebAdmin;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Sync;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Anchoring;
using Cdax.Kodo.Probes.Host;
using Cdax.Kodo.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Kodo;

/// <summary>Bazaar.Server.Kodo as a Bazaar Component (doc 46 section 5.4): the health loop, its journal and the read API behind <see cref="IKodoStatusSource"/>.</summary>
public sealed class KodoServerComponent : ICdaxModule
{
    /// <summary>Configuration section for the module (doc 46 section 4: <c>Bazaar:Kodo</c>).</summary>
    public const string SectionName = "Bazaar:Kodo";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "kodo",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["wire", "security", "alerts", "notifications"],
        Provides: ["feature:kodo-health"],
        Description: "Kodo health module: runs a health loop over company services, keeps a journal, and serves its status read API.",
        Tags: ["observability"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, KodoServerEndpoints>();
        services.AddModuleHealth(Manifest);
        services.AddBazaarKodo(configuration);
    }
}

/// <summary>Composition for Bazaar.Server.Kodo.</summary>
public static class KodoServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Kodo monitor, its hosted loop, <see cref="IKodoStatusSource"/> and the <c>kodo</c> stream on <c>/ws</c> (gate and publisher). Reads <c>Bazaar:Kodo</c>: <c>Enabled</c>,
    /// <c>DataDirectory</c>, <c>TickSeconds</c>, <c>HeartbeatSeconds</c>, <c>NonCriticalGraceSeconds</c>, <c>JournalMemoryRecords</c>,
    /// <c>DataVolumePath</c>, <c>IncludeClockDrift</c>, <c>UseJournalStore</c>, <c>JournalRetentionDays</c>, <c>CheckpointsEnabled</c>, <c>CheckpointMaxRecords</c>, <c>CheckpointIntervalSeconds</c>, <c>AnchorRetrySeconds</c>, <c>AnchorFilePath</c> and <c>Settings:&lt;kodo.key&gt;</c> for the section 20 catalogue. Bound by hand, no
    /// reflection. With <c>Enabled</c> false nothing is registered that runs. Every registration is TryAdd, so a host or test can
    /// substitute first (a stream publisher, host readings, a clock).
    /// </summary>
    public static IServiceCollection AddBazaarKodo(this IServiceCollection services, IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        KodoServerOptions options = ReadOptions(configuration?.GetSection(KodoServerComponent.SectionName));
        services.TryAddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);

        // Mirrors Kodo's in-client alerts to the Alert module when it is composed (doc 96 section 2). Absent, Kodo's own routing is unchanged.
        services.AddSingleton<Cdax.Kodo.Responder.IAlertChannel>(sp => new KodoAlertChannel(sp.GetService<Bazaar.Server.Alerts.IAlertPublisher>()));

        // Kodo's Responder alert router and dispatcher (doc 46 16.1), so a state change or a flap reaches the channels. Only the channels
        // that have an implementation are routed to: push exists only with the Notifications registry and an owner wake-target source (KodoAlertChannels); Kodo has no email, webhook or chat adapters here yet, and a channel
        // with nothing behind it would only count failures against its breaker. The in-client channel always stays (critical needs it).
        services.TryAddSingleton(sp => KodoAlertRouting.OptionsFor(options, KodoAlertChannels.Resolve(sp).Select(c => c.Kind)));
        services.TryAddSingleton(sp => new Cdax.Kodo.Responder.AlertRouter(sp.GetRequiredService<Cdax.Kodo.Responder.AlertOptions>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(sp => new Cdax.Kodo.Responder.AlertDispatcher(sp.GetRequiredService<Cdax.Kodo.Responder.AlertRouter>(), KodoAlertChannels.Resolve(sp)));
        services.TryAddSingleton<KodoAlertService>();
        // Incident notifications (doc 46 16.3, 16.9) go through the SAME router and dispatcher as the monitor and the timer, so an incident alert
        // shares dedupe, grouping, rate limits and breakers with state-change alerts and reaches the Alert module through KodoAlertChannel.
        // The Incidents module hands this to its IncidentController when it is composed.
        services.TryAddSingleton(sp => new Cdax.Kodo.Incidents.IncidentNotifier(
            sp.GetRequiredService<Cdax.Kodo.Responder.AlertRouter>(),
            sp.GetRequiredService<Cdax.Kodo.Responder.AlertDispatcher>(),
            sp.GetRequiredService<TimeProvider>()));
        // The owner's acknowledgement in the Alert module stops Kodo escalating the same alert (no-op when the Alert module is absent).
        services.AddSingleton<Bazaar.Server.Alerts.IAlertSubscriber>(sp => new KodoAlertAcknowledgeSubscriber(sp));

        // The web panel's Kodo section reads through this port (doc 51 section 5); the TUI reads the snapshot file instead.
        services.TryAddSingleton<IAdminKodoSource>(sp => new KodoAdminSource(sp.GetRequiredService<IKodoStatusSource>(), sp.GetRequiredService<TimeProvider>()));
        // The Responder needs the approval services; without them every control is refused as not wired and nothing runs.
        services.TryAddSingleton<IKodoControlHandler>(sp =>
            sp.GetService<IOwnerApprovalEnqueuer>() is { } enqueuer && sp.GetService<IApprovalStore>() is { } store
                ? new KodoResponder(enqueuer, store, sp.GetServices<IKodoActionRunner>(), sp.GetRequiredService<TimeProvider>(), options.UnattendedRecoveries)
                : new UnwiredKodoControlHandler());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKodoActionRunner, IsolateRunner>());
        services.AddSingleton<IKodoActionRunner>(sp => new IncidentExitRunner(sp.GetService<Cdax.Kodo.Incidents.IncidentController>()));
        services.TryAddSingleton<Cdax.Kodo.Responder.IApprovalGate>(sp =>
            sp.GetService<IOwnerApprovalEnqueuer>() is { } enqueuer && sp.GetService<IApprovalStore>() is { } store
                ? new OwnerApprovalGate(enqueuer, store, sp.GetRequiredService<TimeProvider>())
                : null!); // Absent approval services: resolves to null so incident mode degrades to no_incident_support instead of throwing.
        if (!string.IsNullOrWhiteSpace(options.DataDirectory))
        {
            services.TryAddSingleton<ISentinelCommandChannel>(sp => new FileSentinelCommandChannel(options.DataDirectory, sp.GetRequiredService<TimeProvider>()));
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IKodoActionRunner, SentinelRestartRunner>());
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IKodoActionRunner, SentinelRollbackRunner>());
        }

        if (!options.Enabled)
        {
            services.TryAddSingleton<IKodoStatusSource, DisabledKodoStatusSource>();
            return services;
        }

        services.TryAddSingleton<IKodoStreamAccess, OwnerOnlyKodoStreamAccess>();
        services.TryAddSingleton<IKodoStreamPublisher>(sp => new KodoWireStreamPublisher(
            sp.GetService<IWireConnectionDirectory>(),
            sp.GetService<SyncOptions>() ?? new SyncOptions(),
            sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IHostReadings, KodoHostReadings>();
        services.TryAddSingleton<KodoMonitor>(sp => new KodoMonitor(
            sp.GetRequiredService<KodoServerOptions>(),
            sp.GetRequiredService<IHostReadings>(),
            sp.GetRequiredService<IKodoStreamPublisher>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<KodoMonitor>>(),
            sp.GetService<IKodoJournalStore>(),
            options.CheckpointsEnabled ? sp.GetService<IKodoCheckpointStore>() : null,
            sp.GetRequiredService<KodoAlertService>()));
        services.TryAddSingleton<IKodoStatusSource>(sp => sp.GetRequiredService<KodoMonitor>());
        services.AddSingleton<IStreamGate>(sp => new KodoStreamGate(
            sp.GetRequiredService<IKodoStatusSource>(),
            sp.GetRequiredService<IKodoStreamAccess>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddHostedService<KodoMonitorService>();
        services.AddHostedService(sp => new KodoAlertTickService(sp.GetRequiredService<KodoAlertService>(), sp.GetRequiredService<TimeProvider>()));
        services.AddHostedService(sp => new SentinelAuditRelay(
            options,
            sp.GetService<IAuditLog>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<SentinelAuditRelay>>()));
        if (options.CheckpointsEnabled && options.UseJournalStore)
        {
            if (options.AnchorFilePath is { } anchorFile)
            {
                services.AddSingleton<IAnchorSink>(new FileAnchorSink(anchorFile));
            }

            services.AddHostedService(sp =>
            {
                IKodoJournalStore? journal = sp.GetService<IKodoJournalStore>();
                IKodoCheckpointStore? checkpoints = sp.GetService<IKodoCheckpointStore>();
                KodoCheckpointScheduler? scheduler = journal is null || checkpoints is null
                    ? null
                    : new KodoCheckpointScheduler(
                        journal,
                        checkpoints,
                        sp.GetServices<IAnchorSink>(),
                        new KodoCheckpointOptions { MaxRecords = options.CheckpointMaxRecords, Interval = options.CheckpointInterval, RetryInterval = options.AnchorRetryInterval },
                        sp.GetRequiredService<TimeProvider>(),
                        sp.GetRequiredService<ILogger<KodoCheckpointScheduler>>(),
                        sp.GetService<IKodoCheckpointSigner>());
                return new KodoCheckpointService(scheduler, options, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<KodoCheckpointService>>());
            });
        }

        return services;
    }

    internal static KodoServerOptions ReadOptions(IConfigurationSection? s)
    {
        KodoServerOptions d = new();
        Dictionary<string, string> operatorValues = [];
        foreach (KodoSettingDefinition definition in KodoSettingKey.All)
        {
            if (s?.GetSection("Settings")[definition.Key] is { Length: > 0 } raw)
            {
                operatorValues[definition.Key] = raw;
            }
        }

        // A value that does not parse, or that loosens a floor, is ignored (the default applies) and reported; the rest still apply.
        KodoSettingsResult result = KodoSettingsValidator.Validate(operatorValues);
        List<string> errors = [.. result.Errors.Select(e => $"{e.Key}: {e.Message}")];
        IReadOnlySet<Cdax.Kodo.Responder.UnattendedRecovery> unattended = new HashSet<Cdax.Kodo.Responder.UnattendedRecovery>();
        if (s?.GetSection("Settings")["kodo.recover.unattended"] is { Length: > 0 } rawUnattended)
        {
            string[] names = rawUnattended.Split(',', StringSplitOptions.None);
            if (Cdax.Kodo.Responder.UnattendedRecoveries.Problem(names) is { } problem)
            {
                errors.Add($"kodo.recover.unattended: {problem}; approval stays required.");
            }
            else
            {
                unattended = Cdax.Kodo.Responder.UnattendedRecoveries.Parse(names);
            }
        }

        KodoCheckpointOptions checkpointDefaults = new();
        KodoCheckpointOptions checkpoint = new()
        {
            MaxRecords = Int(s, "CheckpointMaxRecords", checkpointDefaults.MaxRecords),
            Interval = Seconds(s, "CheckpointIntervalSeconds", checkpointDefaults.Interval),
            RetryInterval = Seconds(s, "AnchorRetrySeconds", checkpointDefaults.RetryInterval),
        };
        if (!checkpoint.IsValid)
        {
            errors.Add("Checkpoint settings: a value is out of range (records 1 to 100000, interval 1 second to 24 hours, retry 1 second to 1 hour); the defaults apply.");
            checkpoint = checkpointDefaults;
        }

        return d with
        {
            CheckpointsEnabled = Bool(s, "CheckpointsEnabled", d.CheckpointsEnabled),
            CheckpointMaxRecords = checkpoint.MaxRecords,
            CheckpointInterval = checkpoint.Interval,
            AnchorRetryInterval = checkpoint.RetryInterval,
            AnchorFilePath = string.IsNullOrWhiteSpace(s?["AnchorFilePath"]) ? d.AnchorFilePath : s["AnchorFilePath"],
            Enabled = Bool(s, "Enabled", d.Enabled),
            DataDirectory = string.IsNullOrWhiteSpace(s?["DataDirectory"]) ? d.DataDirectory : s["DataDirectory"],
            Settings = result.Settings,
            UnattendedRecoveries = unattended,
            SettingErrors = errors,
            TickInterval = Seconds(s, "TickSeconds", d.TickInterval),
            HeartbeatInterval = Seconds(s, "HeartbeatSeconds", d.HeartbeatInterval),
            NonCriticalGrace = Seconds(s, "NonCriticalGraceSeconds", d.NonCriticalGrace),
            JournalMemoryRecords = Int(s, "JournalMemoryRecords", d.JournalMemoryRecords),
            DataVolumePath = string.IsNullOrWhiteSpace(s?["DataVolumePath"]) ? d.DataVolumePath : s["DataVolumePath"]!,
            IncludeClockDrift = Bool(s, "IncludeClockDrift", d.IncludeClockDrift),
            SnapshotFile = SnapshotPath(s),
            UseJournalStore = Bool(s, "UseJournalStore", d.UseJournalStore),
            JournalRetentionDays = Int(s, "JournalRetentionDays", d.JournalRetentionDays),
        };
    }

    // With configuration present the file is on by default (the TUI needs it); an explicitly empty value turns it off.
    private static string? SnapshotPath(IConfigurationSection? s)
    {
        if (s is null)
        {
            return null;
        }

        string? explicitPath = s["SnapshotFile"];
        return explicitPath is { Length: 0 } ? null : KodoSnapshotFile.ResolvePath(explicitPath, s["DataDirectory"]);
    }

    private static bool Bool(IConfigurationSection? s, string key, bool fallback) => bool.TryParse(s?[key], out bool v) ? v : fallback;

    private static int Int(IConfigurationSection? s, string key, int fallback) =>
        int.TryParse(s?[key], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int v) && v > 0 ? v : fallback;

    private static TimeSpan Seconds(IConfigurationSection? s, string key, TimeSpan fallback) =>
        double.TryParse(s?[key], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) && v > 0
            ? TimeSpan.FromSeconds(v)
            : fallback;
}

/// <summary>The status source of a switched-off module: no snapshot, no journal, nothing running.</summary>
internal sealed class DisabledKodoStatusSource : IKodoStatusSource
{
    public bool Enabled => false;

    public global::Cdax.Kodo.Contracts.KodoStatusSnapshotDto? Latest => null;

    public IReadOnlyList<KodoJournalEntryView> RecentJournal(int limit) => [];

    public KodoJournalProofView? JournalProof(long sequence) => null;
}
