namespace Bazaar.Contracts.StatusIncidents;

/// <summary>
/// The status-incidents authoring routes the client and the server share (docs/design/77 sections 6, 7 and 11.2). Paths are relative to
/// the server base address. Every route needs the bearer credential. The public page itself is never served from here: these routes are
/// for the staff who author it. States, phases and origins travel as the lower-case tokens in <see cref="StatusTokens"/>.
/// </summary>
public static class StatusRoutes
{
    /// <summary><c>GET</c>: components, drafts, maintenance, sink freshness and the caller's rights, as a <see cref="StatusOverviewDto"/>.</summary>
    public const string Overview = "status/overview";

    /// <summary><c>GET</c>: the maintenance windows, as a <see cref="MaintenanceLineDto"/> array.</summary>
    public const string Maintenance = "status/maintenance";

    /// <summary><c>POST</c> template: lints a message with the server's linter, body <see cref="LintRequestDto"/>, answer <see cref="LintReportDto"/>.</summary>
    public const string LintTemplate = "status/incidents/{id:guid}/lint";

    /// <summary><c>PUT</c> template: saves a draft update as a new revision, body <see cref="SaveUpdateDto"/>, answer the <see cref="DraftIncidentDto"/>.</summary>
    public const string UpdateTemplate = "status/incidents/{id:guid}/updates/{seq:int}";

    /// <summary><c>GET</c> template: the exact public text of the draft and its diff, as a <see cref="PublishPreviewDto"/>.</summary>
    public const string PreviewTemplate = "status/incidents/{id:guid}/preview";

    /// <summary><c>POST</c> template: publishes the draft, body <see cref="PublishRequestDto"/>. A hash that no longer matches the draft answers 409.</summary>
    public const string PublishTemplate = "status/incidents/{id:guid}/publish";

    /// <summary>The lint path of one incident.</summary>
    public static string Lint(Guid incidentId) => $"status/incidents/{incidentId:D}/lint";

    /// <summary>The update path of one incident update.</summary>
    public static string Update(Guid incidentId, int seq) => $"status/incidents/{incidentId:D}/updates/{seq}";

    /// <summary>The preview path of one incident.</summary>
    public static string Preview(Guid incidentId) => $"status/incidents/{incidentId:D}/preview";

    /// <summary>The publish path of one incident.</summary>
    public static string Publish(Guid incidentId) => $"status/incidents/{incidentId:D}/publish";
}

/// <summary>The wire tokens of the status routes.</summary>
public static class StatusTokens
{
    public const string Operational = "operational";
    public const string Degraded = "degraded";
    public const string Outage = "outage";
    public const string Maintenance = "maintenance";

    public const string Investigating = "investigating";
    public const string Identified = "identified";
    public const string Monitoring = "monitoring";
    public const string Resolved = "resolved";

    public const string OriginUser = "user";
    public const string OriginAgent = "agent";
    public const string OriginKodoSuggestion = "kodo_suggestion";
    public const string OriginPolicy = "policy";

    /// <summary>Error tokens in <see cref="StatusErrorDto.Error"/>.</summary>
    public const string ErrorDenied = "denied";
    public const string ErrorLintBlocked = "lint_blocked";
    public const string ErrorApprovalPending = "approval_pending";
    public const string ErrorNotFound = "not_found";
    public const string ErrorInvalid = "invalid";
    public const string ErrorStalePreview = "stale_preview";
    public const string ErrorUnavailable = "unavailable";
}

/// <summary>One public component with its state. <paramref name="Reason"/> is the public reason, for example "status unknown".</summary>
public sealed record ComponentLineDto(string Id, string Name, string State, string? Reason, bool Overridden);

/// <summary>One draft update of an incident.</summary>
public sealed record DraftUpdateDto(int Seq, string Phase, string Message);

/// <summary>An incident draft, with the updates that would go out with it.</summary>
public sealed record DraftIncidentDto(Guid Id, string Title, string Origin, string[] ComponentNames, DraftUpdateDto[] Updates);

/// <summary>A scheduled maintenance window.</summary>
public sealed record MaintenanceLineDto(Guid Id, string Title, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string[] ComponentNames);

/// <summary>How fresh one sink is. <paramref name="RetainsHistory"/> flags a sink that keeps removed text in its history.</summary>
public sealed record SinkFreshnessDto(string SinkId, DateTimeOffset? LastSuccessAt, int ConsecutiveFailures, string? LastErrorCode, bool RetainsHistory);

/// <summary>What the caller may do (doc 77 section 6.1).</summary>
public sealed record StatusRightsDto(bool CanDraft, bool CanPublish, bool CanManageComponents);

/// <summary>Everything the pane reads in one call.</summary>
public sealed record StatusOverviewDto(
    ComponentLineDto[] Components,
    DraftIncidentDto[] Drafts,
    MaintenanceLineDto[] Maintenance,
    SinkFreshnessDto[] Sinks,
    StatusRightsDto Rights,
    int SnapshotValidForSeconds);

/// <summary>A message to lint.</summary>
public sealed record LintRequestDto(string Message);

/// <summary>The lint result. The rule names are given, never the matched text.</summary>
public sealed record LintReportDto(bool Passed, string[] Rules);

/// <summary>A draft update to save: a phase and a message.</summary>
public sealed record SaveUpdateDto(string Phase, string Message);

/// <summary>One line of the diff from the published state: <c>+</c> added, <c>-</c> removed, a space unchanged.</summary>
public sealed record DiffLineDto(string Kind, string Text);

/// <summary>The exact public text of a draft, its hash and its diff. <paramref name="ContentHash"/> is lower-case hex SHA-256.</summary>
public sealed record PublishPreviewDto(Guid IncidentId, string ContentHash, string PublicText, DiffLineDto[] Diff, DateTimeOffset GeneratedAt, DateTimeOffset ValidUntil);

/// <summary>The publish request: the hash of the preview the person saw.</summary>
public sealed record PublishRequestDto(string ContentHash);

/// <summary>An error as data. <paramref name="Rules"/> names the lint rules that blocked; it never carries the text.</summary>
public sealed record StatusErrorDto(string Error, string[]? Rules = null);
