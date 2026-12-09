using System.Text.Json;
using Bazaar.Approvals;
using Bazaar.Server.AuditAnomaly.Biometric;
using Bazaar.Server.AuditAnomaly.KillSwitch;
using Bazaar.Server.Biometric;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AuditAnomaly.Http;

/// <summary>
/// <c>POST /anomaly/containments/{id}/undo</c> (doc 29 Containment undo, PROPOSED). Owner only. The owner's signature is verified
/// through <see cref="IOwnerSignatureVerifier"/> (which spends the nonce), the assertion is presented to
/// <see cref="ContainmentService.UndoAsync"/> for this request only, and the service's biometric check verifies it. Answers 204
/// undone, 400 malformed, 403 refused (no detail), 404 unknown, 409 already undone, 410 window elapsed, 503 not composed.
/// </summary>
public static class UndoRoutes
{
    public const string Template = "/anomaly/containments/{id}/undo";
    private const int _maxBodyBytes = 16 * 1024;

    public static IEndpointRouteBuilder MapBazaarAuditAnomalyUndo(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapPost(Template, async http =>
            await (await guard(http, UndoAsync).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false));
        return routes;
    }

    private static async Task<IResult> UndoAsync(HttpContext http, PrincipalRef principal)
    {
        if (!string.Equals(principal.Kind, "owner", StringComparison.Ordinal))
            return Status(StatusCodes.Status403Forbidden);

        var sp = http.RequestServices;
        ContainmentService? service;
        try
        {
            service = sp.GetService<ContainmentService>();
        }
        catch (InvalidOperationException)
        {
            // A port of the containment service has no host binding (fail closed).
            return Status(StatusCodes.Status503ServiceUnavailable);
        }

        var verifier = sp.GetService<IOwnerSignatureVerifier>();
        var source = sp.GetService<AmbientUndoAssertionSource>();
        if (service is null || verifier is null || source is null)
            return Status(StatusCodes.Status503ServiceUnavailable);

        if (!Guid.TryParse(http.Request.RouteValues["id"]?.ToString(), out var id) || http.Request.ContentLength > _maxBodyBytes)
            return Status(StatusCodes.Status400BadRequest);
        var dto = await ReadAsync(http).ConfigureAwait(false);
        if (!TryBuild(dto, out var payload, out var signature, out var assertion))
            return Status(StatusCodes.Status400BadRequest);

        // The signature covers exactly this action, this containment and this owner.
        if (!string.Equals(payload.Action, ContainmentUndoArgs.Action, StringComparison.Ordinal)
            || !payload.ArgsHash.AsSpan().SequenceEqual(ContainmentUndoArgs.Hash(id))
            || payload.HumanId != principal.Id)
            return Status(StatusCodes.Status403Forbidden);

        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
        if (await verifier.VerifyAsync(payload, signature, now, http.RequestAborted).ConfigureAwait(false) != OwnerSignatureVerdict.Valid)
            return Status(StatusCodes.Status403Forbidden);

        var who = principal.Id.ToString();
        using var _ = source.Present(who, $"undo containment {id}", new UndoAssertion(assertion, payload));
        using var __ = PresentRelease(sp, dto);
        var result = await service.UndoAsync(id, new Requester(who, IsOwner: true), http.RequestAborted).ConfigureAwait(false);
        return result.Outcome switch
        {
            ContainmentOutcome.Done => Status(StatusCodes.Status204NoContent),
            ContainmentOutcome.RefusedUnknown => Status(StatusCodes.Status404NotFound),
            ContainmentOutcome.RefusedAlreadyUndone => Status(StatusCodes.Status409Conflict),
            ContainmentOutcome.RefusedUndoWindowElapsed => Status(StatusCodes.Status410Gone),
            ContainmentOutcome.Failed => Status(StatusCodes.Status502BadGateway),
            _ => Status(StatusCodes.Status403Forbidden),
        };
    }

    // The kill switch's own signed release, when the kill-switch adapter is composed and the body carries one. A bad one is ignored:
    // the restore then has no release and lifts nothing.
    private static IDisposable? PresentRelease(IServiceProvider sp, UndoRequestDto? dto)
    {
        if (dto?.Release is not { } r || sp.GetService<AmbientReleaseRequestSource>() is not { } releases)
            return null;
        try
        {
            return releases.Present(new ContainmentReleaseRequest(r.AgentId, r.DeviceId, Convert.FromBase64String(r.NonceBase64), r.ExpiresAt, Convert.FromBase64String(r.SignatureBase64)));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static async Task<UndoRequestDto?> ReadAsync(HttpContext http)
    {
        try
        {
            using var ms = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = await http.Request.Body.ReadAsync(buffer, http.RequestAborted).ConfigureAwait(false)) > 0)
            {
                if (ms.Length + read > _maxBodyBytes)
                    return null;
                ms.Write(buffer, 0, read);
            }

            ms.Position = 0;
            return await JsonSerializer.DeserializeAsync(ms, UndoJsonContext.Default.UndoRequestDto, http.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static bool TryBuild(UndoRequestDto? dto, out OwnerPayload payload, out byte[] signature, out BiometricAssertion assertion)
    {
        payload = null!;
        signature = [];
        assertion = null!;
        if (dto?.Payload is not { } p || dto.Biometric is not { } b || dto.SignatureBase64 is null)
            return false;
        try
        {
            payload = new OwnerPayload(p.Action ?? "", p.ApprovalId, Convert.FromBase64String(p.ArgsHashBase64), null, p.HumanId, p.DeviceId ?? "",
                p.IssuedAt, p.ExpiresAt, Convert.FromBase64String(p.NonceBase64));
            signature = Convert.FromBase64String(dto.SignatureBase64);
            assertion = new BiometricAssertion(b.Version, Convert.FromBase64String(b.CredentialIdBase64), Convert.FromBase64String(b.AuthenticatorDataBase64),
                Convert.FromBase64String(b.ClientDataJsonBase64), Convert.FromBase64String(b.SignatureBase64));
            return true;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentNullException)
        {
            return false;
        }
    }

    private static IResult Status(int status) => Results.StatusCode(status);
}
