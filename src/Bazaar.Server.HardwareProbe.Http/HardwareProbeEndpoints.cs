using System.Text.Json;
using System.Text.RegularExpressions;
using Bazaar.Contracts.HardwareProbe;
using Bazaar.Degradation;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.HardwareProbe.Http;

/// <summary>
/// The hardware probe routes (docs/design/74 section 5.6). The host guard authenticates the caller (<c>HttpCallerGuard.Guarded</c>).
/// <c>POST /api/hardware/v1/profile</c>: the owner and human members upload the profile of a client device and get its
/// <see cref="TierReport"/>; the service records it with the caller as the audit actor (<c>hardware.profile.recorded</c>). The device
/// id <c>server</c> is reserved for the host's own probe and is refused. The upload must name the device the connection is bound to
/// (<see cref="HttpCallerItems.BoundDeviceId"/>); a mismatch or a missing binding is a 403 with no write, audited as <c>hardware.upload.denied</c>. <c>GET /api/hardware/v1/profile/{deviceId}</c>: owner only,
/// because a profile is a device fingerprint that is shown to the owner and to no one else (doc 74 section 5.6). Errors are
/// <see cref="HardwareProbeErrorDto"/> bodies.
/// </summary>
public static partial class HardwareProbeEndpoints
{
    /// <summary>Largest accepted upload body, in bytes.</summary>
    public const int MaxBodyBytes = 256 * 1024;

    /// <summary>Most facts one profile may carry.</summary>
    public const int MaxFacts = 2000;

    /// <summary>Most notes one profile may carry.</summary>
    public const int MaxNotes = 200;

    private const string _ownerKind = "owner";
    private const string _humanKind = "human";

    /// <summary>Maps both routes behind the host's guard. A missing service answers 503.</summary>
    public static IEndpointRouteBuilder MapBazaarHardwareProbeRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapPost(HardwareProbeRoutes.Profile, Route(guard, UploadAsync, ownerOnly: false));
        routes.MapGet(HardwareProbeRoutes.ProfileTemplate, Route(guard, ReadAsync, ownerOnly: true));
        return routes;
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex DeviceIdPattern();

    // A RequestDelegate keeps the routes free of reflection (the project is AOT compatible).
    private static RequestDelegate Route(
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard,
        Func<HttpContext, PrincipalRef, Task<IResult>> run,
        bool ownerOnly) =>
        async http => await (await guard(http, (h, principal) =>
            Allowed(principal, ownerOnly) ? RunOrUnavailableAsync(run, h, principal) : Task.FromResult(Error(StatusCodes.Status403Forbidden, "denied")))
            .ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    // A host with no database has no profile store: the refusal becomes 503, not a server error (owner, 2026-12-06).
    private static async Task<IResult> RunOrUnavailableAsync(Func<HttpContext, PrincipalRef, Task<IResult>> run, HttpContext http, PrincipalRef principal)
    {
        try
        {
            return await run(http, principal).ConfigureAwait(false);
        }
        catch (PartUnavailableException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }
    }

    private static bool Allowed(PrincipalRef principal, bool ownerOnly) =>
        string.Equals(principal.Kind, _ownerKind, StringComparison.Ordinal)
        || (!ownerOnly && string.Equals(principal.Kind, _humanKind, StringComparison.Ordinal));

    private static async Task<IResult> UploadAsync(HttpContext http, PrincipalRef principal)
    {
        if (http.RequestServices.GetService<HardwareProbeService>() is not { } service)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        if (http.Request.ContentLength > MaxBodyBytes)
        {
            return Error(StatusCodes.Status413PayloadTooLarge, "too_large");
        }

        HardwareProfileDto? dto;
        try
        {
            using var limited = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = await http.Request.Body.ReadAsync(buffer, http.RequestAborted).ConfigureAwait(false)) > 0)
            {
                if (limited.Length + read > MaxBodyBytes)
                {
                    return Error(StatusCodes.Status413PayloadTooLarge, "too_large");
                }

                limited.Write(buffer, 0, read);
            }

            limited.Position = 0;
            dto = await JsonSerializer.DeserializeAsync(limited, HardwareProbeJsonContext.Default.HardwareProfileDto, http.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            dto = null;
        }

        if (dto is null || dto.Facts is null || dto.Notes is null || dto.Facts.Count > MaxFacts || dto.Notes.Count > MaxNotes
            || dto.DeviceId is null || !DeviceIdPattern().IsMatch(dto.DeviceId)
            || string.Equals(dto.DeviceId, IHardwareProfileReader.ServerDeviceId, StringComparison.OrdinalIgnoreCase)
            || HardwareDtoMapper.FromDto(dto) is not { } profile
            || profile.DeviceClass == DeviceClass.Server)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        // The upload is accepted only for the device the authenticated connection is bound to (docs/design/74 section 5.6), so a member
        // cannot write another device's fingerprint. A caller whose credential carries no device binding fails closed: the owner gets no
        // exemption, because the enrolled-device store can only answer "does this device row match this human and class", not list
        // devices, so "an enrolled device of the owner" cannot be checked from here. Refusals are audited, with no write.
        var actor = Principal.User(principal.Id.ToString("N"));
        var bound = HttpCallerItems.BoundDeviceId(http);
        if (bound is null || !string.Equals(bound, dto.DeviceId, StringComparison.OrdinalIgnoreCase))
        {
            await service.RecordUploadDeniedAsync(actor, dto.DeviceId, bound, bound is null ? "device_unbound" : "device_mismatch", http.RequestAborted).ConfigureAwait(false);
            return Error(StatusCodes.Status403Forbidden, bound is null ? "device_unbound" : "device_mismatch");
        }

        var run = await service.RecordClientProfileAsync(actor, profile, http.RequestAborted).ConfigureAwait(false);
        return Results.Json(HardwareDtoMapper.ToReport(run.Tiers), HardwareProbeJsonContext.Default.TierReport);
    }

    private static async Task<IResult> ReadAsync(HttpContext http, PrincipalRef principal)
    {
        if (http.RequestServices.GetService<HardwareProbeService>() is not { } service)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var deviceId = http.Request.RouteValues["deviceId"]?.ToString();
        if (deviceId is null || !DeviceIdPattern().IsMatch(deviceId))
        {
            return Error(StatusCodes.Status404NotFound, "not_found");
        }

        var profile = await service.CurrentAsync(deviceId, http.RequestAborted).ConfigureAwait(false);
        return profile is null
            ? Error(StatusCodes.Status404NotFound, "not_found")
            : Results.Json(HardwareDtoMapper.ToDto(profile), HardwareProbeJsonContext.Default.HardwareProfileDto);
    }

    private static IResult Error(int status, string code) =>
        Results.Json(new HardwareProbeErrorDto(code), HardwareProbeJsonContext.Default.HardwareProbeErrorDto, statusCode: status);
}
