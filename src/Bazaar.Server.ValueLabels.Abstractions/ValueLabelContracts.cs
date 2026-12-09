using System.Text.Json;

namespace Bazaar.Server.ValueLabels;

/// <summary>Whether a value may be trusted as a high-impact argument (doc 15 "Value labels").</summary>
public enum Integrity
{
    /// <summary>A server-resolved reference, or a literal the session's own trusted inputs contained.</summary>
    Trusted,

    /// <summary>Taken from, or possibly copied from, untrusted content.</summary>
    Untrusted,
}

/// <summary>The setting <c>security.value_labels.mode</c>. <c>off</c> does not loosen the session-level gate, which always applies.</summary>
public enum ValueLabelMode
{
    /// <summary>No check.</summary>
    Off,

    /// <summary>Violations are audited and counted; nothing is blocked. The shipped default.</summary>
    Shadow,

    /// <summary>A violation asks for owner approval (or refuses, for a tool no human may approve). Needs owner approval to set.</summary>
    Enforce,
}

/// <summary>A server-set record attached to one value. Agents cannot set or clear it.</summary>
/// <param name="Provenance">Where the value came from, as a trust tag text.</param>
/// <param name="SourceRefs">Taint source ids or row ids the value came from.</param>
/// <param name="Readers">Principals who may be shown the value, or null for any.</param>
/// <param name="Integrity">Trusted or untrusted.</param>
public sealed record ValueLabel(string Provenance, IReadOnlyList<string> SourceRefs, IReadOnlyList<string>? Readers, Integrity Integrity);

/// <summary>
/// Gives the label of one argument value, by server-tracked reference (never by parsing text). Null means unknown; the check then treats the value
/// as untrusted only when the session has read untrusted input. Several resolvers may be registered; one Untrusted answer wins.
/// </summary>
public interface IValueLabelResolver
{
    /// <summary>The label for the value at <paramref name="argumentPath"/> (a JSON pointer), or null when unknown.</summary>
    ValueLabel? Resolve(Guid sessionId, string argumentPath, JsonElement value);
}

/// <summary>What a tool declares about its parameters when its capability class alone does not say (doc 15: the sink marking of the tool spec).</summary>
/// <param name="Tool">Tool name.</param>
/// <param name="HighImpactPaths">Extra parameters to treat as high impact (JSON pointers), for a tool whose class is not one of the default high-impact classes.</param>
/// <param name="ContentPaths">Body-text parameters: may carry an untrusted label.</param>
/// <param name="BoundedPaths">Parameters whose schema is bounded (enum, range, resolvable id, validated pattern): never a violation.</param>
public sealed record SinkSpec(string Tool, IReadOnlyList<string> HighImpactPaths, IReadOnlyList<string> ContentPaths, IReadOnlyList<string> BoundedPaths);

/// <summary>Which rule a finding came from.</summary>
public enum ValueLabelViolationKind
{
    /// <summary>An untrusted value in a high-impact argument.</summary>
    Integrity,

    /// <summary>A value whose readers set excludes the destination (doc 15 "Readers").</summary>
    Readers,
}

/// <summary>One shadow or enforced finding. Holds paths, never values.</summary>
public sealed record ValueLabelViolation(string AgentId, Guid SessionId, string Tool, IReadOnlyList<string> Paths, ValueLabelMode Mode)
{
    /// <summary>The rule that produced the finding. Defaults to <see cref="ValueLabelViolationKind.Integrity"/>.</summary>
    public ValueLabelViolationKind Kind { get; init; } = ValueLabelViolationKind.Integrity;
}

/// <summary>Who a call sends its arguments to, as the server resolved it (never from argument text).</summary>
/// <param name="Principals">The principals who will see the values (for a GC post, its members; for an email, the recipients).</param>
/// <param name="Public">The destination is open to anyone (a public post, a public repository, a web form).</param>
public sealed record ToolDestination(IReadOnlyList<string> Principals, bool Public);

/// <summary>
/// Gives the destination of a call, from the server's own records. Null means unknown; a value whose readers are restricted then counts as a
/// finding, because it cannot be shown to be allowed. Several may be registered; the first non-null answer is used.
/// </summary>
public interface IToolDestinationResolver
{
    /// <summary>The destination of the call, or null when this resolver does not know it.</summary>
    ToolDestination? Resolve(Guid sessionId, string tool, JsonElement arguments);
}

/// <summary>Where findings go (the audit log, with a counter).</summary>
public interface IValueLabelViolationSink
{
    /// <summary>Records one finding. A failure here never changes the call's outcome.</summary>
    ValueTask RecordAsync(ValueLabelViolation violation, CancellationToken cancellationToken);
}

/// <summary>Reads the current mode.</summary>
public interface IValueLabelModeSource
{
    /// <summary>The mode now. A failed read keeps the last good one; with none it is <see cref="ValueLabelMode.Shadow"/>.</summary>
    ValueTask<ValueLabelMode> GetAsync(CancellationToken cancellationToken);
}
