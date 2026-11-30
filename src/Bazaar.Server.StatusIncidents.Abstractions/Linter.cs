namespace Bazaar.Server.StatusIncidents.Abstractions;

/// <summary>Rule names the linter reports. A violation names the rule, never the matched text (doc 77 section 5 layer 2).</summary>
public static class LintRules
{
    public const string DenySetUnavailable = "deny-set-unavailable";
    public const string AgentName = "agent-name";
    public const string MemberName = "member-name";
    public const string ContainerName = "gc-or-project-name";
    public const string InternalId = "internal-id";
    public const string HostName = "host-name";
    public const string IpAddress = "ip-address";
    public const string EmailAddress = "email-address";
    public const string Url = "url-not-allowed";
    public const string SecretLike = "secret-like";
    public const string FilePath = "file-path";
    public const string TicketId = "ticket-id";
    public const string PullRequestRef = "pull-request-ref";
    public const string ExtraDenylist = "extra-denylist";
    public const string TooLong = "too-long";
    public const string Control = "control-character";
}

/// <summary>One broken rule. Never carries the matched text.</summary>
public sealed record LintViolation(string Rule);

/// <summary>The result of a lint pass. An unavailable deny set is a failed result, not a pass.</summary>
public sealed record LintResult(bool Passed, IReadOnlyList<LintViolation> Violations)
{
    public static LintResult Ok { get; } = new(true, []);
}

/// <summary>Rejects public text that may leak (doc 77 section 5). Runs at authoring and again at publish; fails closed.</summary>
public interface IPublicTextLinter
{
    ValueTask<LintResult> LintAsync(string text, CancellationToken ct);
}

/// <summary>
/// The live deny sets, by rule name (for example <see cref="LintRules.AgentName"/>). The host binds this to the agent, member, GC,
/// project and module registries. A source that cannot load throws; the linter then refuses (fail closed).
/// </summary>
public sealed record DenySets(IReadOnlyDictionary<string, IReadOnlyList<string>> Terms);

/// <summary>Loads the deny sets. No binding means the linter fails closed.</summary>
public interface IDenySetSource
{
    ValueTask<DenySets> LoadAsync(CancellationToken ct);
}
