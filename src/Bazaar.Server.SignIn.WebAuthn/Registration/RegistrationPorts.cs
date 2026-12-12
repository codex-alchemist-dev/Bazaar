using Microsoft.AspNetCore.Http;

namespace Bazaar.Server.SignIn.WebAuthn.Registration;

/// <summary>
/// Names the human who is already signed in on a request, so they can enrol another passkey. The host supplies the adapter
/// (for example over the admin panel session). The default resolves nobody, so only the bootstrap code can register until one is set.
/// </summary>
public interface IRegistrationPrincipalResolver
{
    /// <summary>The signed-in human's principal id, or null when the request carries no valid session.</summary>
    Task<Guid?> ResolveAsync(HttpContext context, CancellationToken ct = default);
}

public sealed class NoSignedInPrincipalResolver : IRegistrationPrincipalResolver
{
    public Task<Guid?> ResolveAsync(HttpContext context, CancellationToken ct = default) => Task.FromResult<Guid?>(null);
}

/// <summary>
/// Names the principal the one-time bootstrap code enrols a first passkey for (doc 32 section 4). The default returns only the operator's
/// <c>signin:webauthn:bootstrapPrincipalId</c>; the Postgres provider falls back to the install's owner row when that key is unset.
/// Null means no principal, so no code is issued and the bootstrap path is closed.
/// </summary>
public interface IBootstrapPrincipalSource
{
    Task<Guid?> ResolveAsync(CancellationToken ct = default);
}

public sealed class ConfiguredBootstrapPrincipalSource(WebAuthnOptions options) : IBootstrapPrincipalSource
{
    public Task<Guid?> ResolveAsync(CancellationToken ct = default) => Task.FromResult(options.BootstrapPrincipalId);
}

/// <summary>Where the one-time bootstrap code is shown to the operator. The default writes to the server's standard error, never to a log.</summary>
public interface IBootstrapCodeSink
{
    void Announce(string code, Guid principalId);
}

public sealed class ConsoleBootstrapCodeSink : IBootstrapCodeSink
{
    public void Announce(string code, Guid principalId)
    {
        // Written straight to the console rather than through ILogger, so the code is not kept by a log sink.
        Console.Error.WriteLine("Bazaar sign-in bootstrap: one-time code to enrol the first passkey for principal " + principalId.ToString("D") + " (loopback only):");
        Console.Error.WriteLine("  " + code);
    }
}

/// <summary>
/// Whether a principal is a real, active person. A passkey for a principal that has no person row could sign in but never get a device
/// (the handoff then fails on the device foreign key), so registration refuses it up front. The default accepts every principal (no person
/// store composed); the Session module replaces it with the person store check.
/// </summary>
public interface IRegistrationPrincipalDirectory
{
    Task<bool> IsActivePersonAsync(Guid principalId, CancellationToken ct = default);
}

public sealed class AnyRegistrationPrincipalDirectory : IRegistrationPrincipalDirectory
{
    public Task<bool> IsActivePersonAsync(Guid principalId, CancellationToken ct = default) => Task.FromResult(true);
}
