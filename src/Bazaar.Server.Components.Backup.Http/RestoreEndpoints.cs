using System.Text.Json;
using Bazaar.Contracts.Restore;
using Bazaar.Server.Components.Backup.Recovery;
using Bazaar.Server.Components.Backup.Restore;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Components.Backup.Http;

/// <summary>
/// The restore routes (doc 33 "Restore rules", doc 48 sections 6 and 7): <c>POST /restore/start</c>, <c>GET /restore/{id}</c> and
/// <c>POST /restore/{id}/confirm-writes</c>. Only the owner may call them. The wizard enforces the restore rules itself (empty
/// target, owner confirmation, hardware key and biometric assertions); this layer only maps the wire to it, names the bundle by a
/// file name inside the operator's inbox, runs one restore at a time, and answers with fixed codes. No wizard message text, path or
/// exception text is ever returned or logged, and the passphrase is never logged.
/// </summary>
public static class RestoreEndpoints
{
    private const int _maxStartBodyBytes = 16 * 1024;
    private const int _maxConfirmBodyBytes = 64 * 1024;
    private const string _ownerKind = "owner";
    private const string _unavailable = "restore_unavailable";

    // The step names the wizard reports. Anything else is shown as "unknown", so wizard text can never leak through a step name.
    private static readonly HashSet<string> _knownSteps = new(StringComparer.Ordinal)
    {
        "start", "verify-bundle", "check-target", "verify-backup-sets", "enter-read-only", "preserve-live-data", "restore-keys",
        "restore-database", "restore-soul-folders", "restore-vault", "rebuild-indexes", "verify-audit-chain",
    };

    /// <summary>Maps the three routes. Every service is looked up per request, so a missing one answers 503.</summary>
    public static IEndpointRouteBuilder MapBazaarRestoreRoutes(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapPost(RestoreRoutes.Start, Route(StartAsync));
        routes.MapGet(RestoreRoutes.StatusTemplate, Route(StatusAsync));
        routes.MapPost(RestoreRoutes.ConfirmWritesTemplate, Route(ConfirmWritesAsync));
        return routes;
    }

    // A RequestDelegate keeps the routes free of reflection (the project is AOT compatible).
    private static RequestDelegate Route(Func<HttpContext, Caller, Task<IResult>> run) =>
        async http =>
        {
            http.Response.Headers.CacheControl = "no-store";
            await (await GuardedAsync(http, run).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);
        };

    private sealed record Caller(Guid OwnerId);

    private static async Task<IResult> GuardedAsync(HttpContext http, Func<HttpContext, Caller, Task<IResult>> run)
    {
        var services = http.RequestServices;
        var wire = services.GetRequiredService<IOptions<WireOptions>>().Value;
        var remote = http.Connection.RemoteIpAddress;
        if (!http.Request.IsHttps && !wire.AllowPlaintextOverlay && remote is not null && !System.Net.IPAddress.IsLoopback(remote))
        {
            return Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        var authenticator = services.GetService<IConnectionAuthenticator>();
        if (authenticator is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, _unavailable);
        }

        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        if (string.IsNullOrEmpty(token))
        {
            return Unauthorized(http);
        }

        var auth = await authenticator.AuthenticateAsync(new HelloCredential(token), new DeviceInfo("http", "http", string.Empty), http.RequestAborted).ConfigureAwait(false);
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        if (!auth.Ok || auth.Principal is null || (auth.ExpiresAt is { } expiry && expiry <= now))
        {
            return Unauthorized(http);
        }

        // Only the owner runs restores (doc 33). A coworker, an agent or any other kind is refused.
        if (!string.Equals(auth.Principal.Kind, _ownerKind, StringComparison.Ordinal))
        {
            return Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        // Fail closed: without a factory and an inbox there is nothing to restore with.
        if (services.GetService<IRestoreWizardFactory>() is null
            || services.GetService<RestoreSessionRegistry>() is null
            || services.GetService<RestoreRouteOptions>() is not { InboxDirectory: { Length: > 0 } })
        {
            return Error(StatusCodes.Status503ServiceUnavailable, _unavailable);
        }

        return await run(http, new Caller(auth.Principal.Id)).ConfigureAwait(false);
    }

    private static async Task<IResult> StartAsync(HttpContext http, Caller caller)
    {
        var services = http.RequestServices;
        var options = services.GetRequiredService<RestoreRouteOptions>();
        var registry = services.GetRequiredService<RestoreSessionRegistry>();

        var raw = await ReadBodyAsync(http, _maxStartBodyBytes).ConfigureAwait(false);
        if (raw.TooLarge)
        {
            return Error(StatusCodes.Status413PayloadTooLarge, "too_large");
        }

        RestoreStartBody? body;
        try
        {
            body = raw.Bytes is null ? null : RestoreStartBody.Parse(raw.Bytes);
        }
        finally
        {
            if (raw.Bytes is not null)
            {
                Array.Clear(raw.Bytes);
            }
        }

        if (body is null)
        {
            return Error(StatusCodes.Status400BadRequest, "malformed");
        }

        using (body)
        {
            if (!body.HasPassphrase || string.IsNullOrWhiteSpace(body.RecoveryCaseId) || body.BundleName is null)
            {
                return Error(StatusCodes.Status400BadRequest, "malformed");
            }

            if (body.PointInTime is { } pit && pit.Offset != TimeSpan.Zero)
            {
                return Error(StatusCodes.Status400BadRequest, "malformed");
            }

            string restoreId;
            if (body.RestoreId is null)
            {
                restoreId = Guid.CreateVersion7().ToString("N");
            }
            else if (IsValidRestoreId(body.RestoreId))
            {
                restoreId = body.RestoreId;
            }
            else
            {
                return Error(StatusCodes.Status400BadRequest, "malformed");
            }

            // The overwrite consent must name this exact restore id, so it cannot be reused or guessed.
            OwnerOverwriteConfirmation? overwrite = null;
            if (body.OverwriteConfirmedRestoreId is not null)
            {
                if (body.RestoreId is null || !string.Equals(body.OverwriteConfirmedRestoreId, restoreId, StringComparison.Ordinal))
                {
                    return Error(StatusCodes.Status400BadRequest, "overwrite_confirmation_mismatch");
                }

                overwrite = new OwnerOverwriteConfirmation(restoreId, caller.OwnerId.ToString("D"));
            }

            switch (RestoreInbox.Resolve(options.InboxDirectory, body.BundleName, out var bundlePath))
            {
                case RestoreInboxResult.Unavailable:
                    return Error(StatusCodes.Status503ServiceUnavailable, _unavailable);
                case RestoreInboxResult.Invalid:
                    return Error(StatusCodes.Status400BadRequest, "invalid_bundle_name");
                case RestoreInboxResult.NotFound:
                    return Error(StatusCodes.Status404NotFound, "bundle_not_found");
            }

            if (registry.HasActive())
            {
                return Error(StatusCodes.Status409Conflict, "restore_in_progress");
            }

            RestoreWizard wizard;
            try
            {
                wizard = services.GetRequiredService<IRestoreWizardFactory>().Create(restoreId);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                RestoreLog.CreateFailed(Logger(services), ex.GetType().Name);
                return Error(StatusCodes.Status503ServiceUnavailable, _unavailable);
            }

            if (!string.Equals(wizard.RestoreId, restoreId, StringComparison.Ordinal))
            {
                return Error(StatusCodes.Status503ServiceUnavailable, _unavailable);
            }

            var session = new RestoreSession(wizard, body.RecoveryCaseId!);
            switch (registry.TryAdd(session))
            {
                case RestoreAddResult.InProgress:
                    return Error(StatusCodes.Status409Conflict, "restore_in_progress");
                case RestoreAddResult.IdTaken:
                    return Error(StatusCodes.Status409Conflict, "restore_exists");
            }

            // The wizard's request type holds a string; this is the only place one is made, and it goes straight into the request.
            var request = new RestoreWizardRequest(bundlePath, body.TakePassphrase(), body.RecoveryCaseId!, body.PointInTime, overwrite);
            var stopping = services.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None;
            var logger = Logger(services);
            _ = Task.Run(() => RunAsync(session, request, logger, stopping), CancellationToken.None);

            return Json(ToStatus(session), StatusCodes.Status202Accepted);
        }
    }

    private const string _logCategory = "Bazaar.Server.Components.Backup.Http.Restore";

    private static ILogger Logger(IServiceProvider services) =>
        services.GetService<ILoggerFactory>()?.CreateLogger(_logCategory) ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    private static async Task RunAsync(RestoreSession session, RestoreWizardRequest request, ILogger logger, CancellationToken stopping)
    {
        try
        {
            session.Outcome = await session.Wizard.RunAsync(request, stopping).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Writes stay off. Only the exception type is logged: its text could echo a path or a value.
            session.Crashed = true;
            RestoreLog.RunFailed(logger, session.Wizard.RestoreId, ex.GetType().Name);
        }
    }

    private static Task<IResult> StatusAsync(HttpContext http, Caller caller)
    {
        var id = http.Request.RouteValues["restoreId"] as string;
        var session = id is null || !IsValidRestoreId(id) ? null : http.RequestServices.GetRequiredService<RestoreSessionRegistry>().Find(id);
        return Task.FromResult(session is null
            ? Error(StatusCodes.Status404NotFound, "restore_not_found")
            : Json(ToStatus(session), StatusCodes.Status200OK));
    }

    private static async Task<IResult> ConfirmWritesAsync(HttpContext http, Caller caller)
    {
        var services = http.RequestServices;
        var caseSource = services.GetService<IRestoreRecoveryCaseSource>();
        if (caseSource is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, _unavailable);
        }

        var id = http.Request.RouteValues["restoreId"] as string;
        var session = id is null || !IsValidRestoreId(id) ? null : services.GetRequiredService<RestoreSessionRegistry>().Find(id);
        if (session is null)
        {
            return Error(StatusCodes.Status404NotFound, "restore_not_found");
        }

        var raw = await ReadBodyAsync(http, _maxConfirmBodyBytes).ConfigureAwait(false);
        if (raw.TooLarge)
        {
            return Error(StatusCodes.Status413PayloadTooLarge, "too_large");
        }

        RestoreConfirmWritesDto? dto = null;
        try
        {
            dto = raw.Bytes is null ? null : JsonSerializer.Deserialize(raw.Bytes, RestoreContractsJsonContext.Default.RestoreConfirmWritesDto);
        }
        catch (JsonException)
        {
        }

        if (dto is null || !TryBase64(dto.Assertion, out var assertion) || !TryBase64(dto.BiometricAssertion, out var biometric))
        {
            return Error(StatusCodes.Status400BadRequest, "malformed");
        }

        try
        {
            // The owner names the restore twice (path and body), so a stray or replayed call cannot confirm another restore.
            if (!string.Equals(dto.ConfirmedRestoreId, id, StringComparison.Ordinal))
            {
                return Error(StatusCodes.Status400BadRequest, "confirmation_mismatch");
            }

            if (session.Wizard.State != RestoreState.AwaitingOwnerConfirmation)
            {
                return Error(StatusCodes.Status409Conflict, "wrong_state");
            }

            RecoveryCase? recoveryCase;
            try
            {
                recoveryCase = await caseSource.FindAsync(session.RecoveryCaseId, http.RequestAborted).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RestoreLog.CaseFailed(Logger(services), ex.GetType().Name);
                return Error(StatusCodes.Status503ServiceUnavailable, _unavailable);
            }

            try
            {
                await session.Wizard.ConfirmWritesAsync(
                    new OwnerWriteConfirmation(session.Wizard.RestoreId, caller.OwnerId.ToString("D")),
                    recoveryCase,
                    assertion,
                    biometric,
                    http.RequestAborted).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // The wizard refused (and audited it). A lost race on the state is a conflict; anything else is a refusal.
                return session.Wizard.State == RestoreState.AwaitingOwnerConfirmation
                    ? Error(StatusCodes.Status403Forbidden, "confirmation_refused")
                    : Error(StatusCodes.Status409Conflict, "wrong_state");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RestoreLog.ConfirmFailed(Logger(services), ex.GetType().Name);
                return Error(StatusCodes.Status500InternalServerError, "confirm_failed");
            }

            return Json(ToStatus(session), StatusCodes.Status200OK);
        }
        finally
        {
            Array.Clear(assertion);
            Array.Clear(biometric);
        }
    }

    private static RestoreStatusDto ToStatus(RestoreSession session)
    {
        var state = session.Crashed ? RestoreState.Failed : session.Wizard.State;

        // The wizard marks itself failed just before its outcome is stored; until then the run is still ending.
        if (state == RestoreState.Failed && !session.Crashed && session.Outcome is null)
        {
            state = RestoreState.Running;
        }

        var name = state switch
        {
            RestoreState.NotStarted => RestoreStateNames.NotStarted,
            RestoreState.Running => RestoreStateNames.Running,
            RestoreState.AwaitingOwnerConfirmation => RestoreStateNames.AwaitingOwnerConfirmation,
            RestoreState.WritesEnabled => RestoreStateNames.WritesEnabled,
            _ => RestoreStateNames.Failed,
        };

        if (state != RestoreState.Failed)
        {
            return new RestoreStatusDto(session.Wizard.RestoreId, name, AuditRowsVerified: session.Outcome?.AuditVerification?.RowsChecked);
        }

        var step = session.Outcome?.FailedStep;
        return new RestoreStatusDto(
            session.Wizard.RestoreId,
            name,
            step is not null && _knownSteps.Contains(step) ? step : "unknown",
            "restore_failed",
            session.Outcome?.AuditVerification?.RowsChecked);
    }

    private readonly record struct RawBody(byte[]? Bytes, bool TooLarge);

    private static async Task<RawBody> ReadBodyAsync(HttpContext http, int max)
    {
        if (http.Request.ContentLength is { } length && length > max)
        {
            return new RawBody(null, true);
        }

        var buffer = new byte[max + 1];
        var total = 0;
        try
        {
            int read;
            while (total <= max && (read = await http.Request.Body.ReadAsync(buffer.AsMemory(total, buffer.Length - total), http.RequestAborted).ConfigureAwait(false)) > 0)
            {
                total += read;
            }
        }
        catch (Exception)
        {
            Array.Clear(buffer);
            throw;
        }

        if (total > max)
        {
            Array.Clear(buffer);
            return new RawBody(null, true);
        }

        var bytes = buffer.AsSpan(0, total).ToArray();
        Array.Clear(buffer);
        return new RawBody(bytes, false);
    }

    private static bool TryBase64(string? value, out byte[] bytes)
    {
        bytes = [];
        if (value is null)
        {
            return false;
        }

        var buffer = new byte[value.Length * 3 / 4 + 3];
        if (!Convert.TryFromBase64String(value, buffer, out var written))
        {
            return false;
        }

        bytes = buffer.AsSpan(0, written).ToArray();
        Array.Clear(buffer);
        return true;
    }

    /// <summary>A restore id the owner may pick: 8 to 64 characters of letters, digits, dash and underscore.</summary>
    internal static bool IsValidRestoreId(string id)
    {
        if (id.Length is < 8 or > 64)
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static IResult Unauthorized(HttpContext http)
    {
        http.Response.Headers.WWWAuthenticate = "Bearer";
        return Error(StatusCodes.Status401Unauthorized, "unauthorized");
    }

    private static IResult Json(RestoreStatusDto value, int status) =>
        Results.Json(value, RestoreContractsJsonContext.Default.RestoreStatusDto, statusCode: status);

    private static IResult Error(int status, string code) =>
        Results.Json(new RestoreErrorDto(code), RestoreContractsJsonContext.Default.RestoreErrorDto, statusCode: status);
}
