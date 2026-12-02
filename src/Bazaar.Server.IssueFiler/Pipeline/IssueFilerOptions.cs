using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.IssueFiler;

/// <summary>
/// The module's settings (doc 70 section 8). Every default is the most protective one, so a fresh install files nothing. Bound from
/// <c>Bazaar:IssueFiler</c>; the settings registry rows and their approval flow are wired by the settings work package.
/// </summary>
public sealed class IssueFilerOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:IssueFiler";

    /// <summary>Master switch (<c>issuefiler.enabled</c>). Off means no outbound call at all.</summary>
    public bool Enabled { get; set; }

    /// <summary>The ceiling for every consent row (<c>issuefiler.default_mode</c>).</summary>
    public ConsentMode DefaultMode { get; set; } = ConsentMode.Off;

    /// <summary>New issues per UTC day, all sources (<c>issuefiler.issues_per_day</c>), 0 to 200.</summary>
    public int IssuesPerDay { get; set; } = 20;

    /// <summary>New issues per signal kind per hour (<c>issuefiler.per_kind_per_hour</c>), 0 to 50.</summary>
    public int PerKindPerHour { get; set; } = 5;

    /// <summary>Days an undecided hold lives (<c>issuefiler.hold_retention_days</c>), 1 to 30.</summary>
    public int HoldRetentionDays { get; set; } = 7;

    /// <summary>Minutes between syncs of open references (<c>issuefiler.sync_interval_minutes</c>), 5 to 1440.</summary>
    public int SyncIntervalMinutes { get; set; } = 60;

    /// <summary>Quiet time after a close before a versionless recurrence may reopen it (<c>issuefiler.reopen_quiet_minutes</c>).</summary>
    public int ReopenQuietMinutes { get; set; } = 60;

    /// <summary>Whether a versionless recurrence reopens a closed issue (<c>issuefiler.reopen_versionless</c>).</summary>
    public bool ReopenVersionless { get; set; }

    /// <summary>Body size cap in bytes (<c>issuefiler.max_body_bytes</c>), 1024 to 65536.</summary>
    public int MaxBodyBytes { get; set; } = 16384;

    /// <summary>The sink issues go to.</summary>
    public string SinkId { get; set; } = "issue-filer-sink-github";

    /// <summary>The sink destination (<c>issuefiler.sink.github.destination</c>), empty for none.</summary>
    public string Destination { get; set; } = string.Empty;

    /// <summary>Whether crash filing passes through this module instead of doc 43's inline filer (<c>issuefiler.source.crash.enabled</c>).</summary>
    public bool CrashSourceEnabled { get; set; }

    /// <summary>Whether loop-guard trips are reported outward (<c>issuefiler.source.agent.loop_guard.enabled</c>).</summary>
    public bool LoopGuardSourceEnabled { get; set; }

    /// <summary>Whether Kodo incidents and silent modules are reported (<c>issuefiler.source.kodo.enabled</c>).</summary>
    public bool KodoSourceEnabled { get; set; }

    /// <summary>Whether sandbox chaos findings are reported (<c>issuefiler.source.chaos.enabled</c>, PROPOSED).</summary>
    public bool ChaosSourceEnabled { get; set; }

    /// <summary>How long a component stays red before it files (<c>issuefiler.source.kodo.min_open_minutes</c>), 0 to 1440.</summary>
    public int KodoMinOpenMinutes { get; set; } = 30;

    /// <summary>GitHub App installation that holds the destination repository (PROPOSED <c>issuefiler.sink.github.installation_id</c>, doc 70 section 8). Zero means not set.</summary>
    public long GitHubInstallationId { get; set; }

    /// <summary>The service principal id the sink acts as when it asks for a token (PROPOSED <c>issuefiler.sink.github.act_as</c>). Empty means not set.</summary>
    public string GitHubActAs { get; set; } = string.Empty;

    /// <summary>Scope id of the install, for install-level consent rows.</summary>
    public string InstallScopeId { get; set; } = "self";

    /// <summary>Name of the filing install, printed in each issue body.</summary>
    public string FiledBy { get; set; } = "Bazaar";

    /// <summary>Reads the section by hand (no reflection, so the module stays AOT-clean). Unparseable values keep the safe default.</summary>
    public void ApplyConfiguration(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        Enabled = Bool(section["Enabled"], Enabled);
        DefaultMode = Enum.TryParse<ConsentMode>(section["DefaultMode"], true, out var mode) ? mode : DefaultMode;
        IssuesPerDay = Int(section["IssuesPerDay"], IssuesPerDay);
        PerKindPerHour = Int(section["PerKindPerHour"], PerKindPerHour);
        HoldRetentionDays = Int(section["HoldRetentionDays"], HoldRetentionDays);
        SyncIntervalMinutes = Int(section["SyncIntervalMinutes"], SyncIntervalMinutes);
        ReopenQuietMinutes = Int(section["ReopenQuietMinutes"], ReopenQuietMinutes);
        ReopenVersionless = Bool(section["ReopenVersionless"], ReopenVersionless);
        MaxBodyBytes = Int(section["MaxBodyBytes"], MaxBodyBytes);
        SinkId = section["SinkId"] is { Length: > 0 } sink ? sink : SinkId;
        Destination = section["Destination"] ?? Destination;
        InstallScopeId = section["InstallScopeId"] is { Length: > 0 } scope ? scope : InstallScopeId;
        GitHubInstallationId = long.TryParse(section["GitHubInstallationId"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var inst) ? inst : GitHubInstallationId;
        LoopGuardSourceEnabled = Bool(section["LoopGuardSourceEnabled"], LoopGuardSourceEnabled);
        KodoSourceEnabled = Bool(section["KodoSourceEnabled"], KodoSourceEnabled);
        ChaosSourceEnabled = Bool(section["ChaosSourceEnabled"], ChaosSourceEnabled);
        KodoMinOpenMinutes = Int(section["KodoMinOpenMinutes"], KodoMinOpenMinutes);
        CrashSourceEnabled = Bool(section["CrashSourceEnabled"], CrashSourceEnabled);
        GitHubActAs = section["GitHubActAs"] ?? GitHubActAs;
        FiledBy = section["FiledBy"] is { Length: > 0 } by ? by : FiledBy;

        static bool Bool(string? text, bool fallback) => bool.TryParse(text, out var v) ? v : fallback;
        static int Int(string? text, int fallback) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    }

    /// <summary>Save-time validation (doc 70 section 8). Returns the problems, empty when valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (IssuesPerDay is < 0 or > 200)
        {
            problems.Add("issues_per_day must be 0 to 200");
        }

        if (PerKindPerHour is < 0 or > 50)
        {
            problems.Add("per_kind_per_hour must be 0 to 50");
        }

        if (PerKindPerHour > IssuesPerDay)
        {
            problems.Add("per_kind_per_hour must not exceed issues_per_day");
        }

        if (HoldRetentionDays is < 1 or > 30)
        {
            problems.Add("hold_retention_days must be 1 to 30");
        }

        if (SyncIntervalMinutes is < 5 or > 1440)
        {
            problems.Add("sync_interval_minutes must be 5 to 1440");
        }

        if (ReopenQuietMinutes is < 0 or > 10080)
        {
            problems.Add("reopen_quiet_minutes must be 0 to 10080");
        }

        if (MaxBodyBytes is < 1024 or > 65536)
        {
            problems.Add("max_body_bytes must be 1024 to 65536");
        }

        if (Enabled && string.IsNullOrWhiteSpace(Destination))
        {
            problems.Add("enabled needs a sink destination");
        }

        return problems;
    }
}
