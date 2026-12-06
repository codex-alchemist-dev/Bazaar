// TODO(component): move to the Company component project when PR #125 merges.
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Gc;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Org;

/// <summary>
/// The owner write routes for the Org graph (doc 24 section 2). All three are owner-only, and each is checked by the guard the host
/// passes in, which also puts the owner's <see cref="OrgActor"/> into <see cref="ActorItem"/>. A request without that actor is
/// refused with 403 here as well, so the module never writes for an anonymous or agent caller.
/// <list type="bullet">
/// <item><c>POST /company/org/loans</c>: starts a loan. Body <c>{fromAgentId, toAgentId, projectId, noticeGcId, startsAt, endsAt?}</c>. 201 with the edge.</item>
/// <item><c>POST /company/org/loans/{id}/end</c>: ends a loan. Body <c>{expectedVersion, noticeGcId}</c>. 200 with the edge.</item>
/// <item><c>POST /company/org/relations/reports-to</c>: sets or replaces the live reports_to edge of one agent in one scope. Body
/// <c>{fromAgentId, toAgentId, projectId}</c> (projectId null is company-wide). 200 with the edge, also when it is unchanged.</item>
/// </list>
/// Status codes: 400 bad body; 403 not the owner; 404 unknown loan id; 409 refused by the rules (a cycle, a second live loan or
/// reports_to in one scope, an ended loan, a stale version or a concurrent change); 422 an unknown agent or a self-edge.
/// </summary>
/// <remarks>
/// Org edges grant no authority (doc 24 section 2). These routes change who an item is routed to for approval and who is listed as
/// on loan to a project; access still comes only from grants and the Identity Service. Nothing here issues a permission.
/// </remarks>
public static class OrgWriteRoutes
{
    /// <summary>Start a loan.</summary>
    public const string LoansPath = "/company/org/loans";

    /// <summary>End a loan. The <c>{id}</c> segment is the relation id.</summary>
    public const string EndLoanPath = "/company/org/loans/{id}/end";

    /// <summary>Set or replace a reports_to edge.</summary>
    public const string ReportsToPath = "/company/org/relations/reports-to";

    /// <summary>The <see cref="HttpContext.Items"/> key the host's owner guard fills with the owner's <see cref="OrgActor"/>.</summary>
    public const string ActorItem = "bazaar.org.actor";

    private const int _maxBodyBytes = 4096;

    /// <summary>Maps the three write routes. The host passes its owner guard; a non-null guard result is returned as it is.</summary>
    public static IEndpointRouteBuilder MapCompanyOrgWrites(this IEndpointRouteBuilder routes, Func<HttpContext, ValueTask<IResult?>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);

        // RequestDelegate with the POST method metadata, as in OrgReadRoute: no reflection, so the module stays AOT-safe.
        routes.Map(LoansPath, Endpoint(guard, StartLoanAsync)).WithMetadata(new HttpMethodMetadata(["POST"]));
        routes.Map(EndLoanPath, Endpoint(guard, EndLoanAsync)).WithMetadata(new HttpMethodMetadata(["POST"]));
        routes.Map(ReportsToPath, Endpoint(guard, SetReportsToAsync)).WithMetadata(new HttpMethodMetadata(["POST"]));
        return routes;
    }

    private static RequestDelegate Endpoint(Func<HttpContext, ValueTask<IResult?>> guard, Func<HttpContext, Task<IResult>> handle) =>
        async http =>
        {
            var refused = await guard(http);
            IResult result;
            if (refused is not null)
            {
                result = refused;
            }
            else if (http.Items[ActorItem] is OrgActor { Kind: AuthorKind.Owner })
            {
                result = await handle(http);
            }
            else
            {
                result = Error(StatusCodes.Status403Forbidden, "owner_only");
            }

            await result.ExecuteAsync(http);
        };

    private static async Task<IResult> StartLoanAsync(HttpContext http)
    {
        using var body = await ReadObjectAsync(http.Request, http.RequestAborted);
        if (body is null)
        {
            return BadBody();
        }

        var root = body.RootElement;
        if (!TryGuid(root, "fromAgentId", out var lent) || !TryGuid(root, "toAgentId", out var lead)
            || !TryGuid(root, "projectId", out var project) || !TryGuid(root, "noticeGcId", out var noticeGc)
            || !TryDate(root, "startsAt", out var startsAt))
        {
            return BadBody();
        }

        DateTimeOffset? endsAt = null;
        if (root.TryGetProperty("endsAt", out var ends) && ends.ValueKind != JsonValueKind.Null)
        {
            if (!ends.TryGetDateTimeOffset(out var planned))
            {
                return BadBody();
            }

            endsAt = planned;
        }

        if (await UnknownAgentAsync(http, lent, lead) is { } unknown)
        {
            return unknown;
        }

        var loans = http.RequestServices.GetRequiredService<OrgLoanService>();
        var result = await loans.StartAsync(
            new StartLoanRequest(lent, lead, project, startsAt, endsAt), Actor(http), OrgSettings.Default, noticeGc, http.RequestAborted);
        return result.Outcome switch
        {
            OrgLoanOutcome.Applied => Relation(StatusCodes.Status201Created, result.Relation!),
            OrgLoanOutcome.Invalid => Error(StatusCodes.Status400BadRequest, "invalid_loan", result.Reason),
            OrgLoanOutcome.NotFound => Error(StatusCodes.Status404NotFound, "not_found", result.Reason),
            _ => Error(StatusCodes.Status409Conflict, "loan_refused", result.Reason),
        };
    }

    private static async Task<IResult> EndLoanAsync(HttpContext http)
    {
        if (!Guid.TryParse(http.Request.RouteValues["id"] as string, out var id))
        {
            return BadBody();
        }

        using var body = await ReadObjectAsync(http.Request, http.RequestAborted);
        if (body is null)
        {
            return BadBody();
        }

        var root = body.RootElement;
        if (!root.TryGetProperty("expectedVersion", out var version) || !version.TryGetInt64(out var expected) || expected < 1
            || !TryGuid(root, "noticeGcId", out var noticeGc))
        {
            return BadBody();
        }

        var loans = http.RequestServices.GetRequiredService<OrgLoanService>();
        var result = await loans.EndAsync(id, expected, Actor(http), OrgSettings.Default, noticeGc, http.RequestAborted);
        return result.Outcome switch
        {
            OrgLoanOutcome.Applied => Relation(StatusCodes.Status200OK, result.Relation!),
            OrgLoanOutcome.NotFound => Error(StatusCodes.Status404NotFound, "not_found", result.Reason),
            // An ended loan is read-only (doc 24 section 2), so ending it again or ending a non-loan is a state conflict.
            OrgLoanOutcome.Invalid => Error(StatusCodes.Status409Conflict, "loan_not_editable", result.Reason),
            _ => Error(StatusCodes.Status409Conflict, "loan_conflict", result.Reason),
        };
    }

    private static async Task<IResult> SetReportsToAsync(HttpContext http)
    {
        using var body = await ReadObjectAsync(http.Request, http.RequestAborted);
        if (body is null)
        {
            return BadBody();
        }

        var root = body.RootElement;
        if (!TryGuid(root, "fromAgentId", out var from) || !TryGuid(root, "toAgentId", out var to) || !TryNullableGuid(root, "projectId", out var project))
        {
            return BadBody();
        }

        if (await UnknownAgentAsync(http, from, to) is { } unknown)
        {
            return unknown;
        }

        var reportsTo = http.RequestServices.GetRequiredService<OrgReportsToService>();
        var result = await reportsTo.SetAsync(from, to, project, Actor(http), http.RequestAborted);
        return result.Outcome switch
        {
            OrgReportsToOutcome.Applied or OrgReportsToOutcome.Unchanged => Relation(StatusCodes.Status200OK, result.Relation!),
            OrgReportsToOutcome.Refused => Error(StatusCodes.Status422UnprocessableEntity, "invalid_edge", result.Reason),
            OrgReportsToOutcome.Cycle => Error(StatusCodes.Status409Conflict, "reports_to_cycle", result.Reason),
            _ => Error(StatusCodes.Status409Conflict, "reports_to_conflict", result.Reason),
        };
    }

    private static OrgActor Actor(HttpContext http) => (OrgActor)http.Items[ActorItem]!;

    /// <summary>422 when any id is not a listed agent. The directory is the Agents module's, read through <see cref="IOrgDirectory"/>.</summary>
    private static async Task<IResult?> UnknownAgentAsync(HttpContext http, params Guid[] ids)
    {
        var agents = await http.RequestServices.GetRequiredService<IOrgDirectory>().ListAgentsAsync(http.RequestAborted);
        foreach (var id in ids)
        {
            if (!agents.Any(agent => agent.Id == id))
            {
                return Error(StatusCodes.Status422UnprocessableEntity, "unknown_agent", $"No agent has id {id:D}.");
            }
        }

        return null;
    }

    /// <summary>Reads the body as one JSON object. Null for an empty, oversized, malformed or non-object body.</summary>
    private static async Task<JsonDocument?> ReadObjectAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength is > _maxBodyBytes)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > _maxBodyBytes)
            {
                return null;
            }
        }

        try
        {
            var document = JsonDocument.Parse(buffer.ToArray());
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document;
            }

            document.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryGuid(JsonElement root, string name, out Guid value)
    {
        value = default;
        return root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String && element.TryGetGuid(out value);
    }

    /// <summary>A guid, or null. The property must be present: an absent projectId is a bad body, not company-wide.</summary>
    private static bool TryNullableGuid(JsonElement root, string name, out Guid? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var element))
        {
            return false;
        }

        if (element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind == JsonValueKind.String && element.TryGetGuid(out var guid))
        {
            value = guid;
            return true;
        }

        return false;
    }

    private static bool TryDate(JsonElement root, string name, out DateTimeOffset value)
    {
        value = default;
        return root.TryGetProperty(name, out var element) && element.TryGetDateTimeOffset(out value);
    }

    private static IResult BadBody() => Error(StatusCodes.Status400BadRequest, "bad_request");

    private static IResult Relation(int status, OrgRelation relation) => Render(status, json =>
    {
        json.WriteString("id", relation.Id);
        json.WriteString("kind", relation.Kind == OrgRelationKind.ReportsTo ? "reports_to" : "lent_to");
        json.WriteString("fromAgentId", relation.FromAgentId);
        json.WriteString("toAgentId", relation.ToAgentId);
        if (relation.ProjectId is { } projectId)
        {
            json.WriteString("projectId", projectId);
        }
        else
        {
            json.WriteNull("projectId");
        }

        json.WriteString("startsAt", relation.StartsAt);
        if (relation.EndsAt is { } endsAt)
        {
            json.WriteString("endsAt", endsAt);
        }
        else
        {
            json.WriteNull("endsAt");
        }

        json.WriteNumber("version", relation.Version);
    });

    private static IResult Error(int status, string code, string? reason = null) => Render(status, json =>
    {
        json.WriteString("error", code);
        if (reason is not null)
        {
            json.WriteString("reason", reason);
        }
    });

    private static IResult Render(int status, Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            write(json);
            json.WriteEndObject();
        }

        return Results.Text(Encoding.UTF8.GetString(stream.ToArray()), "application/json", statusCode: status);
    }
}
