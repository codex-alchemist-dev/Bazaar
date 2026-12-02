using System.Globalization;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.IssueFiler;

/// <summary>
/// The Issue Filer keys of docs/design/70-issue-filer.md section 8. All are install scope, changed by the owner or operator. Every default is
/// the protective one, so a fresh install files nothing. Turning a key toward more outward reach (enabling, <c>auto</c>, a destination, a
/// versionless reopen) needs Tier 2 approval; tightening never waits. Floors (redaction, residual scan, consent) are not keys.
/// </summary>
public static class IssueFilerSettings
{
    private static readonly SettingRole _ownerOrOperator = SettingRole.Owner | SettingRole.Operator;

    /// <summary><c>issuefiler.enabled</c>: the master switch.</summary>
    public static readonly SettingKey<bool> Enabled = new(
        "issuefiler.enabled", false, SettingScope.Install, _ownerOrOperator,
        "Let the Issue Filer file issues. Off means no outbound call at all.", ApprovalTier.Tier2, requiresApprovalFor: on => on);

    /// <summary><c>issuefiler.default_mode</c>: the ceiling for every consent row.</summary>
    public static readonly SettingKey<ConsentMode> DefaultMode = new(
        "issuefiler.default_mode", ConsentMode.Off, SettingScope.Install, _ownerOrOperator,
        "off, ask or auto. The most any consent row can reach.", ApprovalTier.Tier2, requiresApprovalFor: mode => mode == ConsentMode.Auto);

    /// <summary><c>issuefiler.issues_per_day</c>.</summary>
    public static readonly SettingKey<int> IssuesPerDay = new("issuefiler.issues_per_day", 20, SettingScope.Install, _ownerOrOperator, "New issues per UTC day, all sources.", validate: InRange(0, 200));

    /// <summary><c>issuefiler.per_kind_per_hour</c>.</summary>
    public static readonly SettingKey<int> PerKindPerHour = new("issuefiler.per_kind_per_hour", 5, SettingScope.Install, _ownerOrOperator, "New issues per signal kind per hour.", validate: InRange(0, 50));

    /// <summary><c>issuefiler.hold_retention_days</c>.</summary>
    public static readonly SettingKey<int> HoldRetentionDays = new("issuefiler.hold_retention_days", 7, SettingScope.Install, _ownerOrOperator, "Days an undecided hold is kept before it expires.", validate: InRange(1, 30));

    /// <summary><c>issuefiler.sync_interval_minutes</c>.</summary>
    public static readonly SettingKey<int> SyncIntervalMinutes = new("issuefiler.sync_interval_minutes", 60, SettingScope.Install, _ownerOrOperator, "Minutes between reads of live issue state.", validate: InRange(5, 1440));

    /// <summary><c>issuefiler.reopen_quiet_minutes</c>.</summary>
    public static readonly SettingKey<int> ReopenQuietMinutes = new("issuefiler.reopen_quiet_minutes", 60, SettingScope.Install, _ownerOrOperator, "Quiet minutes after a close before a versionless recurrence may reopen it.", validate: InRange(0, 10080));

    /// <summary><c>issuefiler.reopen_versionless</c>.</summary>
    public static readonly SettingKey<bool> ReopenVersionless = new(
        "issuefiler.reopen_versionless", false, SettingScope.Install, _ownerOrOperator,
        "Reopen a closed issue when a signal with no version recurs.", ApprovalTier.Tier2, requiresApprovalFor: on => on);

    /// <summary><c>issuefiler.max_body_bytes</c>.</summary>
    public static readonly SettingKey<int> MaxBodyBytes = new("issuefiler.max_body_bytes", 16384, SettingScope.Install, _ownerOrOperator, "The longest issue body, in bytes.", validate: InRange(1024, 65536));

    /// <summary><c>issuefiler.sink.github.destination</c>: <c>owner/name</c> or empty.</summary>
    public static readonly SettingKey<string> GitHubDestination = new(
        "issuefiler.sink.github.destination", string.Empty, SettingScope.Install, _ownerOrOperator,
        "The GitHub repository issues go to, as owner/name. Empty files nothing.", ApprovalTier.Tier2,
        validate: value => value.Length == 0 || IsRepo(value) ? null : "must be empty or owner/name.",
        requiresApprovalFor: value => value.Length > 0);

    /// <summary><c>issuefiler.sink.github.installation_id</c> (PROPOSED): the App installation, as digits, or empty.</summary>
    public static readonly SettingKey<string> GitHubInstallationId = new(
        "issuefiler.sink.github.installation_id", string.Empty, SettingScope.Install, _ownerOrOperator,
        "The GitHub App installation that holds the destination repository. Empty means not set.", ApprovalTier.Tier2,
        validate: value => value.Length == 0 || long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? null : "must be empty or a positive number.",
        requiresApprovalFor: value => value.Length > 0);

    /// <summary><c>issuefiler.sink.github.act_as</c> (PROPOSED): the service principal the sink acts as, or empty.</summary>
    public static readonly SettingKey<string> GitHubActAs = new(
        "issuefiler.sink.github.act_as", string.Empty, SettingScope.Install, _ownerOrOperator,
        "The service principal id the GitHub sink asks for a token as. Empty means not set.", ApprovalTier.Tier2,
        validate: value => value.Length == 0 || value.Length <= 128 && !value.Any(char.IsControl) ? null : "must be empty or a short id without control characters.",
        requiresApprovalFor: value => value.Length > 0);

    /// <summary><c>issuefiler.source.crash.enabled</c>: crash filing goes through this module instead of doc 43's inline filer.</summary>
    public static readonly SettingKey<bool> CrashSourceEnabled = new(
        "issuefiler.source.crash.enabled", false, SettingScope.Install, _ownerOrOperator,
        "Route crash filing through the Issue Filer instead of the inline crash filer.");

    /// <summary><c>issuefiler.source.agent.loop_guard.enabled</c>: report loop-guard trips outward, aggregated only. Needs owner approval to enable.</summary>
    public static readonly SettingKey<bool> LoopGuardSourceEnabled = new(
        "issuefiler.source.agent.loop_guard.enabled", false, SettingScope.Install, _ownerOrOperator,
        "Report loop-guard trips as aggregated issues (no agent names, GCs or text).", ApprovalTier.Tier2, requiresApprovalFor: on => on);

    /// <summary><c>issuefiler.source.kodo.enabled</c>: report sustained Kodo incidents and silent modules.</summary>
    public static readonly SettingKey<bool> KodoSourceEnabled = new(
        "issuefiler.source.kodo.enabled", false, SettingScope.Install, _ownerOrOperator,
        "Report sustained red Kodo components and silent modules as issues.");

    /// <summary><c>issuefiler.source.kodo.min_open_minutes</c>.</summary>
    public static readonly SettingKey<int> KodoMinOpenMinutes = new(
        "issuefiler.source.kodo.min_open_minutes", 30, SettingScope.Install, _ownerOrOperator,
        "Minutes a Kodo component must stay red before an issue is filed, so flapping files nothing.", validate: InRange(0, 1440));

    /// <summary><c>issuefiler.source.chaos.enabled</c> (PROPOSED): report sandbox chaos findings.</summary>
    public static readonly SettingKey<bool> ChaosSourceEnabled = new(
        "issuefiler.source.chaos.enabled", false, SettingScope.Install, _ownerOrOperator,
        "Report sandbox chaos findings (data-loss invariant failures, missed abort deadlines) as issues.", ApprovalTier.Tier2, requiresApprovalFor: on => on);

    /// <summary><c>issuefiler.consent.show_in_dashboard</c>.</summary>
    public static readonly SettingKey<bool> ShowConsentInDashboard = new(
        "issuefiler.consent.show_in_dashboard", true, SettingScope.Install, _ownerOrOperator,
        "Show the current consent per signal kind in the dashboard.");

    /// <summary>Every key this module registers.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        Enabled, DefaultMode, IssuesPerDay, PerKindPerHour, HoldRetentionDays, SyncIntervalMinutes, ReopenQuietMinutes, ReopenVersionless,
        MaxBodyBytes, GitHubDestination, GitHubInstallationId, GitHubActAs, CrashSourceEnabled, LoopGuardSourceEnabled, KodoSourceEnabled, KodoMinOpenMinutes, ChaosSourceEnabled, ShowConsentInDashboard,
    ];

    private static Func<int, string?> InRange(int min, int max) =>
        value => value >= min && value <= max ? null : $"must be {min} to {max}.";

    private static bool IsRepo(string value)
    {
        var parts = value.Split('/');
        return parts.Length == 2 && parts.All(p => p.Length is > 0 and <= 100 && p.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && p is not ("." or ".."));
    }
}

/// <summary>Registers the Issue Filer keys with the settings registry.</summary>
public sealed class IssueFilerSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => IssueFilerSettings.All;
}

/// <summary>Pulls the operator's settings into the running module's options.</summary>
public interface IIssueFilerSettingsRefresher
{
    /// <summary>Reads the settings again. A bad or unreadable value keeps the last good one; this never throws except on cancellation.</summary>
    ValueTask RefreshAsync(CancellationToken ct = default);
}

/// <summary>Reads the keys from the settings store into the singleton <see cref="IssueFilerOptions"/> the pipeline and sync hold.</summary>
public sealed class IssueFilerSettingsRefresher(ISettingStore store, Microsoft.Extensions.Options.IOptions<IssueFilerOptions> options) : IIssueFilerSettingsRefresher
{
    /// <inheritdoc />
    public async ValueTask RefreshAsync(CancellationToken ct = default)
    {
        var o = options.Value;
        o.Enabled = await ReadAsync(IssueFilerSettings.Enabled, o.Enabled, ct).ConfigureAwait(false);
        o.DefaultMode = await ReadAsync(IssueFilerSettings.DefaultMode, o.DefaultMode, ct).ConfigureAwait(false);
        o.IssuesPerDay = await ReadAsync(IssueFilerSettings.IssuesPerDay, o.IssuesPerDay, ct).ConfigureAwait(false);
        o.PerKindPerHour = await ReadAsync(IssueFilerSettings.PerKindPerHour, o.PerKindPerHour, ct).ConfigureAwait(false);
        o.HoldRetentionDays = await ReadAsync(IssueFilerSettings.HoldRetentionDays, o.HoldRetentionDays, ct).ConfigureAwait(false);
        o.SyncIntervalMinutes = await ReadAsync(IssueFilerSettings.SyncIntervalMinutes, o.SyncIntervalMinutes, ct).ConfigureAwait(false);
        o.ReopenQuietMinutes = await ReadAsync(IssueFilerSettings.ReopenQuietMinutes, o.ReopenQuietMinutes, ct).ConfigureAwait(false);
        o.ReopenVersionless = await ReadAsync(IssueFilerSettings.ReopenVersionless, o.ReopenVersionless, ct).ConfigureAwait(false);
        o.MaxBodyBytes = await ReadAsync(IssueFilerSettings.MaxBodyBytes, o.MaxBodyBytes, ct).ConfigureAwait(false);
        o.Destination = await ReadAsync(IssueFilerSettings.GitHubDestination, o.Destination, ct).ConfigureAwait(false);
        o.CrashSourceEnabled = await ReadAsync(IssueFilerSettings.CrashSourceEnabled, o.CrashSourceEnabled, ct).ConfigureAwait(false);
        o.LoopGuardSourceEnabled = await ReadAsync(IssueFilerSettings.LoopGuardSourceEnabled, o.LoopGuardSourceEnabled, ct).ConfigureAwait(false);
        o.KodoSourceEnabled = await ReadAsync(IssueFilerSettings.KodoSourceEnabled, o.KodoSourceEnabled, ct).ConfigureAwait(false);
        o.ChaosSourceEnabled = await ReadAsync(IssueFilerSettings.ChaosSourceEnabled, o.ChaosSourceEnabled, ct).ConfigureAwait(false);
        o.KodoMinOpenMinutes = await ReadAsync(IssueFilerSettings.KodoMinOpenMinutes, o.KodoMinOpenMinutes, ct).ConfigureAwait(false);
        var installation = await ReadAsync(IssueFilerSettings.GitHubInstallationId, string.Empty, ct).ConfigureAwait(false);
        o.GitHubInstallationId = long.TryParse(installation, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;
        o.GitHubActAs = await ReadAsync(IssueFilerSettings.GitHubActAs, o.GitHubActAs, ct).ConfigureAwait(false);
    }

    private async ValueTask<T> ReadAsync<T>(SettingKey<T> key, T keep, CancellationToken ct)
    {
        try
        {
            return await store.GetAsync(key, cancellationToken: ct).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A bad or unreadable value keeps the last good one.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return keep;
        }
    }
}
