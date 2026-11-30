using Cdax.Core;

namespace Bazaar.Server.StatusIncidents.Abstractions;

/// <summary>Component signals from outside the module (Kodo, through the bridge). Absent means manual status only (doc 77 section 4.1).</summary>
public interface IPublicStatusSource
{
    ValueTask<IReadOnlyList<ComponentSignal>> ReadSignalsAsync(CancellationToken ct);
}

/// <summary>Suggestions to open or resolve a public incident (doc 77 section 6.2). Kodo has no such port today, so it is defined here.</summary>
public interface IIncidentSuggestionSource
{
    ValueTask<IReadOnlyList<IncidentSuggestion>> ReadSuggestionsAsync(CancellationToken ct);
}

/// <summary>The capability names proposed in doc 77 section 15, for registration in the roles table (doc 48 section 4).</summary>
public static class StatusCapabilities
{
    public const string View = "status.view";
    public const string IncidentDraft = "status.incident.draft";
    public const string IncidentPublish = "status.incident.publish";
    public const string ComponentManage = "status.component.manage";
    public const string SinkManage = "status.sink.manage";
    public const string Settings = "status.settings";
}

/// <summary>Answers whether a principal holds a capability. The owner holds all by default. No binding means no one does (fail closed).</summary>
public interface IStatusCapabilityChecker
{
    ValueTask<bool> HasAsync(Principal actor, string capability, CancellationToken ct);
}

/// <summary>Outcome of a publish approval request.</summary>
public enum ApprovalOutcome
{
    Approved,
    Pending,
    Denied,
}

/// <summary>What is asked to be approved. <paramref name="ContentHash"/> binds the approval to the exact public bytes.</summary>
public sealed record PublishApprovalRequest(string Action, Principal Requester, string ContentHash);

/// <summary>The decision. <paramref name="ApprovedBy"/> is set when approved. An approval by an agent is never accepted (doc 32).</summary>
public sealed record PublishApprovalDecision(ApprovalOutcome Outcome, Principal? ApprovedBy);

/// <summary>
/// The doc 15 approval flow for publishing (doc 77 section 6.4). Implementations return approved at once for the owner's own request.
/// </summary>
public interface IPublishApprovalGate
{
    ValueTask<PublishApprovalDecision> RequestAsync(PublishApprovalRequest request, CancellationToken ct);
}

/// <summary>Raised when the snapshot signer cannot sign. Publishing is refused while signing is on (fail closed).</summary>
public sealed class SigningUnavailableException(string message) : InvalidOperationException(message);

/// <summary>A detached signature over canonical JSON (doc 77 section 7.6).</summary>
public sealed record SnapshotSignature(string KeyId, string Algorithm, byte[] Signature);

/// <summary>Signs the canonical snapshot JSON with the status key held in the Identity Service. Keys never leave the implementation.</summary>
public interface ISnapshotSigner
{
    ValueTask<SnapshotSignature> SignAsync(ReadOnlyMemory<byte> canonicalJson, CancellationToken ct);

    /// <summary>The public key document served at <c>/.well-known/bazaar-status-key.json</c>.</summary>
    ValueTask<ReadOnlyMemory<byte>> PublicKeyDocumentAsync(CancellationToken ct);
}

/// <summary>The effective settings (doc 77 section 15). The host adapts the settings registry to this.</summary>
public interface IStatusOptionsProvider
{
    StatusIncidentsOptions Current { get; }
}

/// <summary>Values of the <c>statusincidents.*</c> keys, with the shipped safe defaults.</summary>
public sealed record StatusIncidentsOptions
{
    public bool Enabled { get; init; }
    public string PageTitle { get; init; } = "Service status";
    public string? PageFooter { get; init; }
    public bool ShowVersion { get; init; }
    public bool ComponentAuto { get; init; } = true;
    public int DampingDegradedMinutes { get; init; } = 5;
    public int DampingOutageMinutes { get; init; } = 10;
    public int RecoverMinutes { get; init; } = 5;
    public int SnapshotIntervalSeconds { get; init; } = 300;
    public int ValidForSeconds { get; init; } = 1200;
    public bool SignEnabled { get; init; } = true;
    public FreeTextMode FreeText { get; init; } = FreeTextMode.Lint;
    public IReadOnlyList<string> ExtraDenylist { get; init; } = [];
    public IReadOnlyList<string> AllowedUrlHosts { get; init; } = [];
    public PublishApprovalMode PublishApproval { get; init; } = PublishApprovalMode.Owner;
    public bool KodoSuggest { get; init; } = true;
    public bool AgentDraft { get; init; }
    public bool PolicyAutoPublish { get; init; }
    public int PolicyAfterMinutes { get; init; } = 15;
    public int UptimeWindowDays { get; init; } = 90;
    public int UptimeRetentionDays { get; init; } = 365;
    public IReadOnlySet<string> EnabledSinks { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>The version string shown only when <c>statusincidents.page.show_version</c> is on. Absent means none is shown.</summary>
public interface IStatusVersionSource
{
    string? Version { get; }
}

/// <summary>Setting row names shared with the sink providers (doc 77 section 15).</summary>
public static class StatusSettingNames
{
    /// <summary>The <c>statusincidents.sink.&lt;id&gt;.enabled</c> row of one sink.</summary>
    public static string SinkEnabled(string sinkId) => $"statusincidents.sink.{sinkId}.enabled";
}

/// <summary><c>statusincidents.free_text</c>.</summary>
public enum FreeTextMode
{
    Lint,
    TemplatedOnly,
}

/// <summary><c>statusincidents.publish.approval</c>.</summary>
public enum PublishApprovalMode
{
    Owner,
    Capability,
}
