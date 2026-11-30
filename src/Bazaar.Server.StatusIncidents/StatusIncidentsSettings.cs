using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Settings;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// The <c>statusincidents.*</c> registry rows (doc 77 section 15). All install scope, operator-changed. Defaults are the safest value:
/// off, owner approval, signing on, lint on. Loosening a public-posting control needs owner approval (Tier 2). The per-sink
/// <c>statusincidents.sink.&lt;id&gt;.enabled</c> rows are registered by each sink provider with <see cref="StatusSettingNames.SinkEnabled"/>.
/// The component list is data (<see cref="IStatusComponentStore"/>), not a setting row.
/// </summary>
public static class StatusIncidentsSettings
{
    public static readonly SettingKey<bool> Enabled = new(
        "statusincidents.enabled", false, SettingScope.Install, SettingRole.Operator,
        "Turns the public status page publishing on. Enabling creates a public endpoint, so it needs owner approval.",
        ApprovalTier.Tier2, requiresApprovalFor: v => v);

    public static readonly SettingKey<string> PageTitle = new(
        "statusincidents.page.title", "Service status", SettingScope.Install, SettingRole.Operator,
        "The title of the public page. The default is generic; a company name appears only when set here.",
        validate: v => v.Length is < 1 or > 120 || HasControl(v) ? "must be 1 to 120 characters with no control characters." : null);

    public static readonly SettingKey<string> PageFooter = new(
        "statusincidents.page.footer", string.Empty, SettingScope.Install, SettingRole.Operator,
        "Operator-supplied footer text. Counsel review is needed before any public launch. Empty means none.",
        validate: v => v.Length > 400 || HasControl(v) ? "must be at most 400 characters with no control characters." : null);

    public static readonly SettingKey<bool> ShowVersion = new(
        "statusincidents.page.show_version", false, SettingScope.Install, SettingRole.Operator,
        "Show the server version string on the public page. A version is an identifier, so showing it needs owner approval.",
        ApprovalTier.Tier2, requiresApprovalFor: v => v);

    public static readonly SettingKey<bool> ComponentAuto = new(
        "statusincidents.component.auto", true, SettingScope.Install, SettingRole.Operator,
        "Component state follows the signals of its sources. Manual overrides still apply.");

    public static readonly SettingKey<int> DampingDegraded = new(
        "statusincidents.component.damping_minutes.degraded", 5, SettingScope.Install, SettingRole.Operator,
        "Minutes a degraded signal must hold before the public state changes.", validate: Range(0, 1440));

    public static readonly SettingKey<int> DampingOutage = new(
        "statusincidents.component.damping_minutes.outage", 10, SettingScope.Install, SettingRole.Operator,
        "Minutes an outage signal must hold before the public state changes.", validate: Range(0, 1440));

    public static readonly SettingKey<int> RecoverMinutes = new(
        "statusincidents.component.recover_minutes", 5, SettingScope.Install, SettingRole.Operator,
        "Minutes of green before the public state returns to operational.", validate: Range(0, 1440));

    public static readonly SettingKey<int> SnapshotInterval = new(
        "statusincidents.snapshot.interval_seconds", 300, SettingScope.Install, SettingRole.Operator,
        "Seconds between snapshots (the heartbeat). At least 60.", validate: Range(60, 86400));

    public static readonly SettingKey<int> SnapshotValidFor = new(
        "statusincidents.snapshot.valid_for_seconds", 1200, SettingScope.Install, SettingRole.Operator,
        "Seconds a snapshot is valid. Past this the page says it may be out of date.", validate: Range(60, 604800));

    public static readonly SettingKey<bool> SignEnabled = new(
        "statusincidents.sign.enabled", true, SettingScope.Install, SettingRole.Operator,
        "Sign the snapshot with the status key held in the Identity Service. With no signer bound, publishing is refused while this is on.");

    public static readonly SettingKey<FreeTextMode> FreeText = new(
        "statusincidents.free_text", FreeTextMode.Lint, SettingScope.Install, SettingRole.Operator,
        "lint: written text passes the linter. templated_only: only template text is published. Moving to lint needs owner approval.",
        ApprovalTier.Tier2, requiresApprovalFor: v => v == FreeTextMode.Lint);

    public static readonly SettingKey<IReadOnlyList<string>> ExtraDenylist = new(
        "statusincidents.lint.extra_denylist", [], SettingScope.Install, SettingRole.Operator,
        "Extra terms the linter rejects, on top of the live deny sets.",
        validate: v => v.Count > 500 || v.Any(t => t.Length is < 1 or > 200) ? "at most 500 terms of 1 to 200 characters." : null);

    public static readonly SettingKey<IReadOnlyList<string>> AllowedUrlHosts = new(
        "statusincidents.lint.allowed_url_hosts", [], SettingScope.Install, SettingRole.Operator,
        "Host names that public text may link to. Any other URL is rejected.",
        validate: v => v.Count > 100 || v.Any(t => t.Length is < 1 or > 253 || t.Contains('/', StringComparison.Ordinal)) ? "at most 100 plain host names." : null);

    public static readonly SettingKey<PublishApprovalMode> PublishApproval = new(
        "statusincidents.publish.approval", PublishApprovalMode.Owner, SettingScope.Install, SettingRole.Operator,
        "owner: a non-owner publisher waits for owner approval. capability: any holder of status.incident.publish publishes directly.",
        ApprovalTier.Tier2, requiresApprovalFor: v => v == PublishApprovalMode.Capability);

    public static readonly SettingKey<bool> KodoSuggest = new(
        "statusincidents.kodo.suggest", true, SettingScope.Install, SettingRole.Operator,
        "Create template drafts from Kodo suggestions (when the Kodo bridge is installed).");

    public static readonly SettingKey<bool> AgentDraft = new(
        "statusincidents.agent.draft", false, SettingScope.Install, SettingRole.Operator,
        "Allow an agent to propose a draft through a tool call. Agents can never publish.",
        ApprovalTier.Tier2, requiresApprovalFor: v => v);

    public static readonly SettingKey<bool> PolicyAutoPublish = new(
        "statusincidents.policy.auto_publish", false, SettingScope.Install, SettingRole.Operator,
        "Let the status policy publish the unchanged template draft after the delay. Changes what the company says in public.",
        ApprovalTier.Tier2, requiresApprovalFor: v => v);

    public static readonly SettingKey<int> PolicyAfterMinutes = new(
        "statusincidents.policy.after_minutes", 15, SettingScope.Install, SettingRole.Operator,
        "Minutes an incident must be open before the policy may publish.", validate: Range(1, 1440));

    public static readonly SettingKey<int> UptimeWindowDays = new(
        "statusincidents.uptime.window_days", 90, SettingScope.Install, SettingRole.Operator,
        "Days in the rolling uptime figure.", validate: Range(1, 365));

    public static readonly SettingKey<int> UptimeRetentionDays = new(
        "statusincidents.uptime.retention_days", 365, SettingScope.Install, SettingRole.Operator,
        "Days uptime samples are kept.", validate: Range(1, 3650));

    public static readonly SettingKey<bool> LocalRouteEnabled = new(
        "statusincidents.listener.local_route.enabled", false, SettingScope.Install, SettingRole.Operator,
        "Serve the bundle from the status listener at /public-status/*. Follows the listener's bind floor.",
        ApprovalTier.Tier2, requiresApprovalFor: v => v);

    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        Enabled, PageTitle, PageFooter, ShowVersion, ComponentAuto, DampingDegraded, DampingOutage, RecoverMinutes, SnapshotInterval,
        SnapshotValidFor, SignEnabled, FreeText, ExtraDenylist, AllowedUrlHosts, PublishApproval, KodoSuggest, AgentDraft,
        PolicyAutoPublish, PolicyAfterMinutes, UptimeWindowDays, UptimeRetentionDays, LocalRouteEnabled,
    ];

    private static Func<int, string?> Range(int min, int max) =>
        v => v < min || v > max ? $"must be {min} to {max}." : null;

    private static bool HasControl(string value) => value.Any(char.IsControl);
}

/// <summary>The status module's contribution to the settings registry (doc 03).</summary>
public sealed class StatusIncidentsSettingContribution : ISettingContribution
{
    public IReadOnlyList<SettingDefinition> Settings => StatusIncidentsSettings.All;
}
