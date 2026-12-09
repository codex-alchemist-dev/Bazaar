namespace Bazaar.Server.Kodo;

/// <summary>Who is calling a Kodo route: the authenticated principal. The host's guard sets it; it never comes from the request.</summary>
public sealed record KodoCaller(Guid Id, string Kind);

/// <summary>One control request after the route has checked it: a known control, a key that makes a resend safe, and the caller.</summary>
public sealed record KodoControlRequest(string Control, string IdempotencyKey, KodoCaller Caller);

/// <summary>What the Responder did with a request. <see cref="Accepted"/> means it took responsibility, not that the action finished.</summary>
public sealed record KodoControlOutcome(bool Accepted, string Code, string Message)
{
    /// <summary>The Responder took the request.</summary>
    public static KodoControlOutcome Accept(string message) => new(true, "accepted", message);

    /// <summary>The Responder refused, with a stable code.</summary>
    public static KodoControlOutcome Refuse(string code, string message) => new(false, code, message);
}

/// <summary>
/// The seam to the Responder (doc 46 sections 2 and 14.5): every control goes through it and nothing runs from the pane directly. The
/// Responder owns the approval gate, step-up and the action runners. Until one is registered the default refuses every request.
/// </summary>
public interface IKodoControlHandler
{
    /// <summary>Handles one request. Must be idempotent on <see cref="KodoControlRequest.IdempotencyKey"/>.</summary>
    ValueTask<KodoControlOutcome> HandleAsync(KodoControlRequest request, CancellationToken cancellationToken);
}
