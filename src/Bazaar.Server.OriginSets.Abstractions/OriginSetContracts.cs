using Bazaar.Server.Browser.Abstractions;
using Bazaar.Server.ToolHooks;

namespace Bazaar.Server.OriginSets;

/// <summary>The setting <c>browser.origin_sets.mode</c> (doc 59 section 5).</summary>
public enum OriginSetMode
{
    /// <summary>No check. Does not loosen the hard-taint refusal or rule 3.</summary>
    Off,

    /// <summary>Records what would have been refused and blocks nothing. The shipped default.</summary>
    Shadow,

    /// <summary>Refuses (anonymous pool browsers) or asks (account profiles). Needs owner approval to set.</summary>
    Enforce,
}

/// <summary>The setting <c>browser.origin_sets.account_cross_origin_write</c>. Anonymous pool browsers always refuse.</summary>
public enum AccountCrossOriginWrite
{
    /// <summary>A per-action Tier 2 approval. The default.</summary>
    Ask,

    /// <summary>Refuse, as for an anonymous browser. The stricter value.</summary>
    Refuse,
}

/// <summary>Whether a browser tool call hands page content to the model or sends data to a site.</summary>
public enum BrowserActionKind
{
    /// <summary>Page text, DOM or screenshots reach the model: the domain joins the read set.</summary>
    Read,

    /// <summary>A form submit, a post, typing, or a navigation with data in the URL: the domain must be in the write set.</summary>
    Write,
}

/// <summary>One classified browser tool call.</summary>
/// <param name="SessionKey">The browser session the call belongs to.</param>
/// <param name="Kind">Read or write.</param>
/// <param name="Host">The host as the server resolved it from the request (for a read: the final host after redirects). Never taken from page text.</param>
/// <param name="Profile">The profile class of the browser session.</param>
public sealed record BrowserAction(string SessionKey, BrowserActionKind Kind, string Host, BrowserProfileClass Profile);

/// <summary>
/// Tells the hook which tool calls are browser actions. The browser module registers one; with none the hook has nothing to check. The call is
/// classified before the tool runs (<paramref name="resultJson"/> null) and after it returned.
/// </summary>
public interface IBrowserToolClassifier
{
    /// <summary>The action, or null when the call is not a browser action. For a classifier that needs no I/O; the default answers null.</summary>
    BrowserAction? Classify(HookCallContext context, string? resultJson) => null;

    /// <summary>
    /// The action, or null when the call is not a browser action. A classifier that must look something up (the agent's browser session, the
    /// profile class, the page host) overrides this. The default calls <see cref="Classify"/>.
    /// </summary>
    ValueTask<BrowserAction?> ClassifyAsync(HookCallContext context, string? resultJson, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Classify(context, resultJson));
}

/// <summary>Names the host a classifier uses when the server cannot tell the page host.</summary>
public static class BrowserHosts
{
    /// <summary>
    /// A stand-in host for a read or a write whose real host the server cannot resolve. It is never in a write set, so a read of it counts as an
    /// unrelated read domain and a write to it is a cross-origin write: unknown fails toward the stricter outcome (doc 59 section 5).
    /// </summary>
    public const string Unknown = "unknown.invalid";
}

/// <summary>
/// Gives the host of the page a browser session is showing, from the browser itself (not from page text). The browser module registers one.
/// Without one the classifier uses <see cref="BrowserHosts.Unknown"/>.
/// </summary>
public interface IBrowserPageHostSource
{
    /// <summary>The current page host of the session, or null when it cannot be read.</summary>
    ValueTask<string?> GetHostAsync(string browserSessionId, CancellationToken cancellationToken);
}

/// <summary>One session's sets, as a snapshot.</summary>
/// <param name="Read">Registrable domains whose content reached the model.</param>
/// <param name="Write">Registrable domains the session may send data to.</param>
/// <param name="Overflowed">The session had more domains than the store holds; the read set must then be treated as containing an unknown domain.</param>
public sealed record OriginSets(IReadOnlySet<string> Read, IReadOnlySet<string> Write, bool Overflowed);

/// <summary>The per-session read and write sets. They live in the server, never the guest.</summary>
public interface IOriginSetStore
{
    /// <summary>The session's sets; empty for a session never seen.</summary>
    OriginSets GetSets(string sessionKey);

    /// <summary>Adds a domain to the read set.</summary>
    void AddRead(string sessionKey, string registrableDomain);

    /// <summary>
    /// Adds a domain to the write set: the domain the task was launched for, or one a Tier 2 approval or a site-allowlist vote result added for
    /// writing. A login-free read allowlisting never calls this.
    /// </summary>
    void AddWrite(string sessionKey, string registrableDomain);

    /// <summary>Drops a finished session.</summary>
    void Forget(string sessionKey);
}

/// <summary>Turns a host into its registrable domain, the way the server resolves it from a request.</summary>
public interface IRegistrableDomainResolver
{
    /// <summary>The registrable domain of <paramref name="host"/>, lowercased; the host itself for an IP address or a single label.</summary>
    string Resolve(string host);
}

/// <summary>One finding. Domains only, no content.</summary>
public sealed record OriginSetViolation(string AgentId, Guid SessionId, string BrowserSession, string WriteDomain, IReadOnlyList<string> UnrelatedReadDomains, OriginSetMode Mode, BrowserProfileClass Profile);

/// <summary>Where findings go.</summary>
public interface IOriginSetViolationSink
{
    /// <summary>Records a finding. A failure never changes the call's outcome.</summary>
    ValueTask RecordAsync(OriginSetViolation violation, CancellationToken cancellationToken);
}

/// <summary>Reads the two settings.</summary>
public interface IOriginSetOptionsSource
{
    /// <summary>The mode and the account-profile policy now.</summary>
    ValueTask<(OriginSetMode Mode, AccountCrossOriginWrite Account)> GetAsync(CancellationToken cancellationToken);
}

/// <summary>
/// One audit of a site for writing, by an agent of a higher tier than the requester or by the owner (doc 59 sections 5 and 7: a site joins a
/// write set only after such an audit, because a lower-tier agent can reach a dangerous site it does not understand).
/// </summary>
/// <param name="Domain">The audited site's registrable domain.</param>
/// <param name="AuditorAgentId">The auditing agent, or null when <paramref name="ByOwner"/> is true.</param>
/// <param name="ByOwner">The owner gave it (a Tier 2 approval). The owner outranks every agent, so one such audit is enough.</param>
/// <param name="Approved">The auditor judged the site safe to write to. A refusal from a qualifying auditor vetoes the request.</param>
/// <param name="AuditorSessionUntainted">The auditing session had not read the site's own content or other hard-tainted input.</param>
/// <param name="At">When the audit was given.</param>
public sealed record SiteWriteAudit(string Domain, string? AuditorAgentId, bool ByOwner, bool Approved, bool AuditorSessionUntainted, DateTimeOffset At);

/// <summary>Reads the audits recorded for a site, from the server's own records (the approval and audit stores), never from an agent's say-so.</summary>
public interface ISiteWriteAuditSource
{
    /// <summary>Every audit of <paramref name="registrableDomain"/> the server holds.</summary>
    ValueTask<IReadOnlyList<SiteWriteAudit>> GetAsync(string registrableDomain, CancellationToken cancellationToken);
}

/// <summary>The tier of an agent for audit purposes. A higher number is a higher tier (the roster's frontier lead presets rank above juniors, doc 07).</summary>
public interface IAgentTierSource
{
    /// <summary>The agent's tier, or null when unknown (an unknown agent can neither request nor audit).</summary>
    ValueTask<int?> GetTierAsync(string agentId, CancellationToken cancellationToken);
}

/// <summary>Whether a domain is already on an agent's egress allowlist (doc 16). A write set may never hold a domain egress does not allow.</summary>
public interface IEgressAllowlistCheck
{
    /// <summary>True when the agent's egress allows the domain.</summary>
    ValueTask<bool> AllowsAsync(string agentId, string registrableDomain, CancellationToken cancellationToken);
}

/// <summary>A request to let a session write to a site.</summary>
/// <param name="SessionKey">The browser session whose write set grows.</param>
/// <param name="AgentId">The requesting agent.</param>
/// <param name="Host">The site, as a host; the feed reduces it to its registrable domain.</param>
public sealed record WriteSetRequest(string SessionKey, string AgentId, string Host);

/// <summary>The feed's answer.</summary>
/// <param name="Added">The domain joined the write set.</param>
/// <param name="Reason">A fixed code: <c>added</c>, <c>already_in_write_set</c>, <c>unknown_requester</c>, <c>egress_not_allowed</c>, <c>vetoed</c>, <c>not_enough_audits</c> or <c>audit_unavailable</c>.</param>
public sealed record WriteSetResult(bool Added, string Reason);

/// <summary>Adds a site to a session's write set, only after the higher-tier audit. Nothing else may call <see cref="IOriginSetStore.AddWrite"/> for a site.</summary>
public interface IWriteSetFeed
{
    /// <summary>Adds the site when the audits allow it. Fails closed on any lookup that throws or answers nothing.</summary>
    ValueTask<WriteSetResult> TryAddAsync(WriteSetRequest request, CancellationToken cancellationToken);
}
