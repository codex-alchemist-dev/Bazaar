namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>How the next stage answered a hand-over. It decides the SMTP reply, so a message is never dropped silently.</summary>
public enum MailHandOverOutcome
{
    /// <summary>The next stage owns the message. The sender gets 250.</summary>
    Accepted,

    /// <summary>The next stage cannot take it now. The sender gets 451 and retries later.</summary>
    TemporaryFailure,

    /// <summary>The next stage refuses it for good. The sender gets 554.</summary>
    Rejected,
}

/// <summary>The hand-over result. Carries no text: replies to clients are fixed and never echo internal state.</summary>
public sealed record MailHandOverResult(MailHandOverOutcome Outcome)
{
    /// <summary>The message was taken over.</summary>
    public static MailHandOverResult Accepted { get; } = new(MailHandOverOutcome.Accepted);

    /// <summary>Try again later.</summary>
    public static MailHandOverResult Temporary { get; } = new(MailHandOverOutcome.TemporaryFailure);

    /// <summary>Refused for good.</summary>
    public static MailHandOverResult Rejected { get; } = new(MailHandOverOutcome.Rejected);
}

/// <summary>
/// Where the port 25 receiver hands each accepted message: the existing inbound pipeline (parse limits, screens, quarantine, reader
/// session, taint, doc 22 inbound flow). The receiver does no screening of its own. One call per recipient mailbox. With no pipeline
/// registered the module uses a sink that answers <see cref="MailHandOverOutcome.TemporaryFailure"/>, so mail waits at the sender.
/// </summary>
public interface IInboundMailSink
{
    /// <summary>Takes one raw message for one mailbox. Must not throw for ordinary failures; return a result instead.</summary>
    Task<MailHandOverResult> DeliverAsync(RawMail mail, CancellationToken ct);
}

/// <summary>
/// Where the submission listener hands an authenticated message: the outbound path (tier gate, footer, idempotency, sending). The
/// listener only delivers; From is already the authenticated mailbox. With no outbound path registered the module uses a sink that
/// answers <see cref="MailHandOverOutcome.TemporaryFailure"/>.
/// </summary>
public interface IMailSubmissionSink
{
    /// <summary>Takes one outbound message. Must not throw for ordinary failures; return a result instead.</summary>
    Task<MailHandOverResult> SubmitAsync(OutboundMail mail, CancellationToken ct);
}

/// <summary>Safe defaults used until the pipeline and the outbound path register their sinks: everything waits.</summary>
public sealed class DeferringMailSink : IInboundMailSink, IMailSubmissionSink
{
    /// <inheritdoc />
    public Task<MailHandOverResult> DeliverAsync(RawMail mail, CancellationToken ct) => Task.FromResult(MailHandOverResult.Temporary);

    /// <inheritdoc />
    public Task<MailHandOverResult> SubmitAsync(OutboundMail mail, CancellationToken ct) => Task.FromResult(MailHandOverResult.Temporary);
}

/// <summary>
/// What the module needs from the operator's mail choice: whether the built-in server is the active back end
/// (<c>mail.enabled</c> is true and <c>mail.backend</c> is <c>builtin_server</c>) and the message size cap (<c>mail.max_message_bytes</c>).
/// The mail policy module implements it over its settings. No implementation means inactive.
/// </summary>
public interface IBuiltInMailActivation
{
    /// <summary>Reads the current choice.</summary>
    Task<BuiltInMailActivation> GetAsync(CancellationToken ct);
}

/// <summary>The operator's choice. <see cref="MaxMessageBytes"/> is clamped to the hard cap by the listener options, never trusted raw.</summary>
public sealed record BuiltInMailActivation(bool Active, long MaxMessageBytes);
