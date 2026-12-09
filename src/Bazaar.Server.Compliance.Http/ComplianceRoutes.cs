using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Erasure.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Compliance.Http;

/// <summary>The host's authentication wrapper: runs the handler with the caller's id and kind, or answers the refusal itself.</summary>
public delegate Task<IResult> ComplianceGuard(HttpContext http, Func<HttpContext, Guid, string, Task<IResult>> run);

/// <summary>
/// Owner-only HTTP routes for data-subject requests and compliance reports (doc 48 section 12): <c>POST /compliance/dsr</c>,
/// <c>GET /compliance/dsr</c>, <c>GET /compliance/dsr/{id}</c>, <c>POST /compliance/dsr/{id}/fulfil</c> and
/// <c>GET /compliance/reports/{template}?from=&amp;to=</c>. A caller who is not the owner gets 403; a missing store, engine or report
/// generator answers 503 and nothing runs. Responses carry ids, codes, counts and category names, never personal values.
/// </summary>
public static class ComplianceRoutes
{
    /// <summary>Longest request body the routes read.</summary>
    private const int _maxBodyBytes = 16 * 1024;

    /// <summary>Maps the routes.</summary>
    public static IEndpointRouteBuilder MapCompliance(this IEndpointRouteBuilder routes, ComplianceGuard guarded)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guarded);

        Map(routes, "/compliance/dsr", "POST", guarded, SubmitAsync);
        Map(routes, "/compliance/dsr", "GET", guarded, ListAsync);
        Map(routes, "/compliance/dsr/{id}", "GET", guarded, GetAsync);
        Map(routes, "/compliance/dsr/{id}/fulfil", "POST", guarded, FulfilAsync);
        Map(routes, "/compliance/reports/{template}", "GET", guarded, ReportAsync);
        return routes;
    }

    private static void Map(IEndpointRouteBuilder routes, string path, string method, ComplianceGuard guarded, Func<HttpContext, Guid, Task<IResult>> handler)
    {
        RequestDelegate del = async http =>
        {
            var result = await guarded(http, (h, id, kind) =>
                kind == "owner" ? handler(h, id) : Task.FromResult(Error(StatusCodes.Status403Forbidden, "forbidden")));
            await result.ExecuteAsync(http);
        };
        routes.Map(path, del).WithMetadata(new HttpMethodMetadata([method]));
    }

    private static IResult Error(int status, string code) => Results.Text($$"""{"error":"{{code}}"}""", "application/json", statusCode: status);

    private static IDsrService? Engine(HttpContext http) =>
        http.RequestServices.GetService<IDsrService>() is { IsAvailable: true } engine ? engine : null;

    private static DateTimeOffset Now(HttpContext http) => (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();

    private static async Task<T?> ReadBodyAsync<T>(HttpContext http, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
        where T : class
    {
        if (http.Request.ContentLength is > _maxBodyBytes)
            return null;
        try
        {
            using var limited = new MemoryStream();
            await http.Request.Body.CopyToAsync(limited, http.RequestAborted);
            if (limited.Length > _maxBodyBytes)
                return null;
            limited.Position = 0;
            return await JsonSerializer.DeserializeAsync(limited, info, http.RequestAborted);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<IResult> SubmitAsync(HttpContext http, Guid owner)
    {
        if (Engine(http) is not { } engine)
            return Error(StatusCodes.Status503ServiceUnavailable, "not_configured");

        var body = await ReadBodyAsync(http, ComplianceHttpJson.Default.SubmitBody);
        if (body is null || body.PersonId == Guid.Empty)
            return Error(StatusCodes.Status400BadRequest, "bad_request");

        var result = await engine.SubmitAsync(owner, body.PersonId, body.Kind, http.RequestAborted);
        return result.Succeeded
            ? Results.Json(ToDto(result.Request!, Now(http)), ComplianceHttpJson.Default.RequestDto, statusCode: StatusCodes.Status201Created)
            : Failure(result);
    }

    private static async Task<IResult> ListAsync(HttpContext http, Guid owner)
    {
        if (Engine(http) is not { } engine)
            return Error(StatusCodes.Status503ServiceUnavailable, "not_configured");

        DsrStatus? status = null;
        var statusText = http.Request.Query["status"].ToString();
        if (statusText.Length > 0)
        {
            if (!Enum.TryParse<DsrStatus>(statusText, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
                return Error(StatusCodes.Status400BadRequest, "bad_status");
            status = parsed;
        }

        var limit = int.TryParse(http.Request.Query["limit"], out var l) ? Math.Clamp(l, 1, 200) : 50;
        var now = Now(http);
        var list = await engine.ListAsync(status, limit, http.RequestAborted);
        return Results.Json(new RequestList([.. list.Select(r => ToDto(r, now))]), ComplianceHttpJson.Default.RequestList);
    }

    private static async Task<IResult> GetAsync(HttpContext http, Guid owner)
    {
        if (Engine(http) is not { } engine)
            return Error(StatusCodes.Status503ServiceUnavailable, "not_configured");
        if (!Guid.TryParse(http.Request.RouteValues["id"]?.ToString(), out var id))
            return Error(StatusCodes.Status400BadRequest, "bad_id");

        var result = await engine.GetAsync(id, http.RequestAborted);
        return result.Succeeded ? Results.Json(ToDto(result.Request!, Now(http)), ComplianceHttpJson.Default.RequestDto) : Failure(result);
    }

    private static async Task<IResult> FulfilAsync(HttpContext http, Guid owner)
    {
        if (Engine(http) is not { } engine)
            return Error(StatusCodes.Status503ServiceUnavailable, "not_configured");
        if (!Guid.TryParse(http.Request.RouteValues["id"]?.ToString(), out var id))
            return Error(StatusCodes.Status400BadRequest, "bad_id");

        // The body is optional: export and access need none. A malformed body is a 400, never "no approval".
        OwnerErasureApproval? approval = null;
        if (http.Request.ContentLength is > 0 || http.Request.Headers.ContainsKey("Transfer-Encoding"))
        {
            var body = await ReadBodyAsync(http, ComplianceHttpJson.Default.FulfilBody);
            if (body is null)
                return Error(StatusCodes.Status400BadRequest, "bad_request");
            approval = body.Approval;
        }

        var result = await engine.FulfilAsync(owner, id, approval, http.RequestAborted);
        return result.Succeeded
            ? Results.Json(new FulfilDto(ToDto(result.Request!, Now(http)), result.AccessReport), ComplianceHttpJson.Default.FulfilDto)
            : Failure(result);
    }

    private static async Task<IResult> ReportAsync(HttpContext http, Guid owner)
    {
        if (http.RequestServices.GetService<IComplianceReportGenerator>() is not { } generator)
            return Error(StatusCodes.Status503ServiceUnavailable, "not_configured");

        var template = http.Request.RouteValues["template"]?.ToString() ?? string.Empty;
        if (!generator.TemplateIds.Contains(template, StringComparer.Ordinal))
            return Error(StatusCodes.Status404NotFound, "unknown_template");

        var now = Now(http);
        var from = now.AddDays(-365);
        var until = now;
        var fromText = http.Request.Query["from"].ToString();
        var untilText = http.Request.Query["to"].ToString();
        if ((fromText.Length > 0 && !DateTimeOffset.TryParse(fromText, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out from))
            || (untilText.Length > 0 && !DateTimeOffset.TryParse(untilText, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out until))
            || until <= from)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_range");
        }

        var report = await generator.GenerateAsync(template, from, until, http.RequestAborted);
        return report is null ? Error(StatusCodes.Status404NotFound, "unknown_template") : Results.Json(report, ComplianceHttpJson.Default.ComplianceReport);
    }

    private static IResult Failure(DsrResult result) => result.Error switch
    {
        DsrError.NotConfigured => Error(StatusCodes.Status503ServiceUnavailable, "not_configured"),
        DsrError.NotFound => Error(StatusCodes.Status404NotFound, "not_found"),
        DsrError.AlreadyClosed => Error(StatusCodes.Status409Conflict, "already_closed"),
        DsrError.Conflict => Error(StatusCodes.Status409Conflict, "conflict"),
        DsrError.ApprovalRequired => Error(StatusCodes.Status422UnprocessableEntity, "approval_required"),
        _ => Error(StatusCodes.Status400BadRequest, "bad_request"),
    };

    private static RequestDto ToDto(DataSubjectRequest r, DateTimeOffset now) => new(
        r.Id, r.PersonId, r.Kind, r.Status, r.ReceivedAt, r.DueAt, r.IsOverdue(now), r.ResultRef, r.Outcome, r.Erasure, r.ClosedAt);
}

internal sealed record SubmitBody(Guid PersonId, DsrKind Kind);

internal sealed record FulfilBody(OwnerErasureApproval? Approval);

internal sealed record RequestDto(
    Guid Id,
    Guid PersonId,
    DsrKind Kind,
    DsrStatus Status,
    DateTimeOffset ReceivedAt,
    DateTimeOffset DueAt,
    bool Overdue,
    string? ResultRef,
    string? Outcome,
    DsrErasureSummary? Erasure,
    DateTimeOffset? ClosedAt);

internal sealed record RequestList(RequestDto[] Requests);

internal sealed record FulfilDto(RequestDto Request, AccessReport? AccessReport);

[JsonSerializable(typeof(SubmitBody))]
[JsonSerializable(typeof(FulfilBody))]
[JsonSerializable(typeof(RequestDto))]
[JsonSerializable(typeof(RequestList))]
[JsonSerializable(typeof(FulfilDto))]
[JsonSerializable(typeof(ComplianceReport))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, PropertyNameCaseInsensitive = true)]
internal sealed partial class ComplianceHttpJson : JsonSerializerContext;
