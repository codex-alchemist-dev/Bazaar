using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Bazaar.Contracts.Support;
using Bazaar.Server.StatusIncidents.Abstractions;
using Bazaar.Server.Support.Abstractions;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Support.Http;

/// <summary>
/// The Support pane's routes (docs/design/77 section 9 and 11.1). Each route maps the wire to <see cref="ITicketService"/>, which owns
/// every rule: who may file, what a requester sees, the life cycle, the agent lane, the internal-note filter and the audit entry of each
/// change. Nothing here decides access, so a route cannot be more permissive than the service. The route layer adds three things:
/// the caller must map to a <c>user</c> or <c>agent</c> principal (a service or system caller is refused), a thread the caller may not
/// read answers one 404 that is the same as a missing ticket (a denied read is an error, never an empty thread), and every error is
/// returned as data (<see cref="SupportErrorDto"/>) carrying no ticket content.
/// </summary>
public static class SupportEndpoints
{
    private const int _maxBodyBytes = 64 * 1024;
    private const int _defaultLimit = 50;
    private const string _hiddenTitle = "Linked to something you may not open.";

    /// <summary>
    /// Maps the routes behind the host's own guard (<c>HttpCallerGuard.Guarded</c>: plaintext refusal, bearer check, rate bucket), which runs
    /// the route with the signed-in principal. Services are looked up per request, so a missing or unbound one answers 503.
    /// </summary>
    public static IEndpointRouteBuilder MapBazaarSupportRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapGet(SupportRoutes.Access, Route(guard, AccessAsync));
        routes.MapGet(SupportRoutes.Tickets, Route(guard, ListAsync));
        routes.MapPost(SupportRoutes.Tickets, Route(guard, CreateAsync));
        routes.MapGet(SupportRoutes.TicketTemplate, Route(guard, ThreadAsync));
        routes.MapPost(SupportRoutes.MessagesTemplate, Route(guard, PostAsync));
        routes.MapPost(SupportRoutes.StatusTemplate, Route(guard, StatusAsync));
        routes.MapPost(SupportRoutes.AssignTemplate, Route(guard, AssignAsync));
        routes.MapGet(SupportRoutes.LinksTemplate, Route(guard, LinksAsync));
        routes.MapGet(SupportRoutes.OpenIncidents, Route(guard, OpenIncidentsAsync));
        return routes;
    }

    // A RequestDelegate keeps the routes free of reflection (the project is AOT compatible).
    private static RequestDelegate Route(
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard,
        Func<HttpContext, Principal, Task<IResult>> run) =>
        async http => await (await guard(http, async (h, caller) =>
        {
            if (ActorOf(caller) is not { } actor)
            {
                return Error(StatusCodes.Status403Forbidden, SupportTokens.ErrorDenied);
            }

            try
            {
                return await run(h, actor).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // A port with no production binding (for example no ticket store) throws on resolve: the route is not available.
                return Error(StatusCodes.Status503ServiceUnavailable, SupportTokens.ErrorUnavailable);
            }
        }).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    /// <summary>The owner and a human member act as <c>user</c>; an agent acts as <c>agent</c>. Anything else has no ticket lane.</summary>
    private static Principal? ActorOf(PrincipalRef caller) => caller.Kind switch
    {
        "owner" or "human" => Principal.User(caller.Id.ToString("N")),
        "agent" => Principal.Agent(caller.Id.ToString("N")),
        _ => null,
    };

    private static async Task<IResult> AccessAsync(HttpContext http, Principal actor)
    {
        if (http.RequestServices.GetService<ISupportCapabilityChecker>() is not { } caps)
        {
            return Unavailable();
        }

        var ct = http.RequestAborted;
        var staff = await caps.HasAsync(actor, SupportCapabilities.Staff, ct).ConfigureAwait(false);
        var reassign = await caps.HasAsync(actor, SupportCapabilities.Reassign, ct).ConfigureAwait(false);
        // Reassigning is a staff act (the service's own role rule): the right alone, without staff, is not shown as a right.
        return Results.Json(new SupportAccessDto(actor.ToString(), staff, staff && reassign), SupportContractsJsonContext.Default.SupportAccessDto);
    }

    private static async Task<IResult> ListAsync(HttpContext http, Principal actor)
    {
        if (http.RequestServices.GetService<ITicketService>() is not { } tickets)
        {
            return Unavailable();
        }

        var query = http.Request.Query;
        IReadOnlyCollection<TicketStatus>? statuses = null;
        if (query.TryGetValue("status", out var statusText) && statusText.Count > 0)
        {
            if (!SupportTokenMap.TryParseStatus(statusText[0], out var status))
            {
                return Error(StatusCodes.Status400BadRequest, SupportTokens.ErrorInvalid);
            }

            statuses = [status];
        }

        Principal? assignee = null;
        if (query.TryGetValue("assignee", out var assigneeText) && assigneeText.Count > 0 && !Principal.TryParse(assigneeText[0], out assignee))
        {
            return Error(StatusCodes.Status400BadRequest, SupportTokens.ErrorInvalid);
        }

        _ = int.TryParse(query["offset"], NumberStyles.None, CultureInfo.InvariantCulture, out var offset);
        var limit = int.TryParse(query["limit"], NumberStyles.None, CultureInfo.InvariantCulture, out var asked) ? asked : _defaultLimit;
        var unassigned = string.Equals(query["unassigned"], "true", StringComparison.OrdinalIgnoreCase);

        // Narrowing to the caller's own tickets is the service's job: a requester gets only theirs whatever the query says.
        var page = await tickets.ListAsync(new TicketQuery(statuses, unassigned, assignee, offset, limit), actor, http.RequestAborted).ConfigureAwait(false);
        return Results.Json(page.Items.Select(SupportTokenMap.ToDto).ToArray(), SupportContractsJsonContext.Default.TicketSummaryDtoArray);
    }

    private static async Task<IResult> CreateAsync(HttpContext http, Principal actor)
    {
        if (http.RequestServices.GetService<ITicketService>() is not { } tickets)
        {
            return Unavailable();
        }

        var dto = await ReadAsync(http, SupportContractsJsonContext.Default.NewTicketDto).ConfigureAwait(false);
        if (dto is null || !SupportTokenMap.TryParseCategory(dto.Category, out var category) || dto.Links is null)
        {
            return Error(StatusCodes.Status400BadRequest, SupportTokens.ErrorInvalid);
        }

        var links = new List<NewTicketLink>(dto.Links.Length);
        foreach (var link in dto.Links)
        {
            if (link is null || link.Kind is null || link.Reference is null
                || !Enum.TryParse<TicketLinkKind>(link.Kind, true, out var kind) || !Enum.IsDefined(kind))
            {
                return Error(StatusCodes.Status400BadRequest, SupportTokens.ErrorInvalid);
            }

            links.Add(new NewTicketLink(kind, link.Reference));
        }

        var result = await tickets.CreateAsync(new NewTicket(category, dto.Subject ?? string.Empty, dto.Body ?? string.Empty, links), actor, http.RequestAborted).ConfigureAwait(false);
        return result.Succeeded
            ? Results.Json(SupportTokenMap.ToDto(result.Ticket!), SupportContractsJsonContext.Default.TicketSummaryDto, statusCode: StatusCodes.Status201Created)
            : Failure(result.Error);
    }

    private static async Task<IResult> ThreadAsync(HttpContext http, Principal actor)
    {
        if (http.RequestServices.GetService<ITicketService>() is not { } tickets)
        {
            return Unavailable();
        }

        if (!TryTicketId(http, out var id))
        {
            return NotFound();
        }

        var ct = http.RequestAborted;
        try
        {
            // The read that throws on a denied viewer comes first; it audits the denial. Nothing of the ticket is built before it passes.
            var messages = await tickets.MessagesAsync(id, actor, ct).ConfigureAwait(false);
            var ticket = await tickets.GetAsync(id, actor, ct).ConfigureAwait(false);
            if (!ticket.Succeeded)
            {
                return NotFound();
            }

            var links = await tickets.LinksAsync(id, actor, ct).ConfigureAwait(false);
            var thread = new TicketThreadDto(
                SupportTokenMap.ToDto(ticket.Ticket!),
                [.. messages.Select(m => new TicketMessageDto(m.Seq, m.Author.ToString(), m.Visibility == MessageVisibility.Internal, m.Body, m.Revision, m.PostedAt))],
                [.. links.Select(Chip)]);
            return Results.Json(thread, SupportContractsJsonContext.Default.TicketThreadDto);
        }
        catch (TicketAccessDeniedException)
        {
            return NotFound();
        }
    }

    private static async Task<IResult> LinksAsync(HttpContext http, Principal actor)
    {
        if (http.RequestServices.GetService<ITicketService>() is not { } tickets)
        {
            return Unavailable();
        }

        if (!TryTicketId(http, out var id))
        {
            return NotFound();
        }

        try
        {
            var links = await tickets.LinksAsync(id, actor, http.RequestAborted).ConfigureAwait(false);
            return Results.Json(links.Select(Chip).ToArray(), SupportContractsJsonContext.Default.TicketLinkChipDtoArray);
        }
        catch (TicketAccessDeniedException)
        {
            return NotFound();
        }
    }

    /// <summary>A chip never carries the reference or the resolver's title for a target the caller may not open.</summary>
    private static TicketLinkChipDto Chip(ResolvedTicketLink link) => link.CanOpen
        ? new TicketLinkChipDto(link.Link.Kind.ToString(), link.Link.Ref, link.Title, true)
        : new TicketLinkChipDto(link.Link.Kind.ToString(), string.Empty, _hiddenTitle, false);

    private static async Task<IResult> PostAsync(HttpContext http, Principal actor)
    {
        if (http.RequestServices.GetService<ITicketService>() is not { } tickets)
        {
            return Unavailable();
        }

        if (!TryTicketId(http, out var id))
        {
            return NotFound();
        }

        var dto = await ReadAsync(http, SupportContractsJsonContext.Default.PostMessageDto).ConfigureAwait(false);
        if (dto is null || dto.Body is null)
        {
            return Error(StatusCodes.Status400BadRequest, SupportTokens.ErrorInvalid);
        }

        var visibility = dto.Internal ? MessageVisibility.Internal : MessageVisibility.Public;
        var result = await tickets.PostAsync(id, new NewMessage(dto.Body, visibility), actor, http.RequestAborted).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return Failure(result.Error);
        }

        var m = result.Message!;
        return Results.Json(
            new TicketMessageDto(m.Seq, m.Author.ToString(), m.Visibility == MessageVisibility.Internal, m.Body, m.Revision, m.PostedAt),
            SupportContractsJsonContext.Default.TicketMessageDto,
            statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> StatusAsync(HttpContext http, Principal actor)
    {
        if (http.RequestServices.GetService<ITicketService>() is not { } tickets)
        {
            return Unavailable();
        }

        if (!TryTicketId(http, out var id))
        {
            return NotFound();
        }

        var dto = await ReadAsync(http, SupportContractsJsonContext.Default.ChangeStatusDto).ConfigureAwait(false);
        if (dto is null || !SupportTokenMap.TryParseStatus(dto.Status, out var target))
        {
            return Error(StatusCodes.Status400BadRequest, SupportTokens.ErrorInvalid);
        }

        var result = await tickets.ChangeStatusAsync(id, target, actor, http.RequestAborted).ConfigureAwait(false);
        return result.Succeeded ? Results.Json(SupportTokenMap.ToDto(result.Ticket!), SupportContractsJsonContext.Default.TicketSummaryDto) : Failure(result.Error);
    }

    private static async Task<IResult> AssignAsync(HttpContext http, Principal actor)
    {
        if (http.RequestServices.GetService<ITicketService>() is not { } tickets)
        {
            return Unavailable();
        }

        if (!TryTicketId(http, out var id))
        {
            return NotFound();
        }

        var dto = await ReadAsync(http, SupportContractsJsonContext.Default.AssignDto).ConfigureAwait(false);
        Principal? assignee = null;
        if (dto is null || (dto.Assignee is not null && !Principal.TryParse(dto.Assignee, out assignee)))
        {
            return Error(StatusCodes.Status400BadRequest, SupportTokens.ErrorInvalid);
        }

        var result = await tickets.AssignAsync(id, assignee, actor, http.RequestAborted).ConfigureAwait(false);
        return result.Succeeded ? Results.Json(SupportTokenMap.ToDto(result.Ticket!), SupportContractsJsonContext.Default.TicketSummaryDto) : Failure(result.Error);
    }

    /// <summary>
    /// The open public incidents for the report form. Reads the status module's incident store when it is installed; without it the route
    /// answers 503 and the pane says the list is unknown rather than showing "none". Only titles and phases of published incidents go out.
    /// </summary>
    private static async Task<IResult> OpenIncidentsAsync(HttpContext http, Principal actor)
    {
        if (http.RequestServices.GetService<ISupportCapabilityChecker>() is not { } caps)
        {
            return Unavailable();
        }

        if (!await caps.HasAsync(actor, SupportCapabilities.File, http.RequestAborted).ConfigureAwait(false))
        {
            return Error(StatusCodes.Status403Forbidden, SupportTokens.ErrorDenied);
        }

        if (http.RequestServices.GetService<IStatusIncidentStore>() is not { } incidents)
        {
            return Unavailable();
        }

        var all = await incidents.ListIncidentsAsync(http.RequestAborted).ConfigureAwait(false);
        var open = all
            .Where(i => i.State == IncidentState.Published)
            .OrderByDescending(i => i.PublishedAt)
            .Select(i => new KnownIncidentDto(i.Title, SupportTokenMap.PhaseToken(i.Phase)))
            .ToArray();
        return Results.Json(open, SupportContractsJsonContext.Default.KnownIncidentDtoArray);
    }

    private static bool TryTicketId(HttpContext http, out TicketId id) => TicketId.TryParse(http.Request.RouteValues["id"]?.ToString(), out id);

    private static async Task<T?> ReadAsync<T>(HttpContext http, JsonTypeInfo<T> info)
        where T : class
    {
        if (http.Request.ContentLength is > _maxBodyBytes)
        {
            return null;
        }

        try
        {
            using var limited = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = await http.Request.Body.ReadAsync(buffer, http.RequestAborted).ConfigureAwait(false)) > 0)
            {
                if (limited.Length + read > _maxBodyBytes)
                {
                    return null;
                }

                limited.Write(buffer, 0, read);
            }

            limited.Position = 0;
            return await JsonSerializer.DeserializeAsync(limited, info, http.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IResult NotFound() => Error(StatusCodes.Status404NotFound, SupportTokens.ErrorNotFound);

    private static IResult Unavailable() => Error(StatusCodes.Status503ServiceUnavailable, SupportTokens.ErrorUnavailable);

    private static IResult Error(int status, string token) =>
        Results.Json(new SupportErrorDto(token), SupportContractsJsonContext.Default.SupportErrorDto, statusCode: status);

    /// <summary>A refused call, as data. The status code says the class (403 role, 404 missing, 429 limits, 409 state); the token says which.</summary>
    private static IResult Failure(TicketError? error) => error switch
    {
        TicketError.NotFound => NotFound(),
        TicketError.Forbidden or TicketError.CategoryNotAllowed => Error(StatusCodes.Status403Forbidden, SupportTokens.ErrorDenied),
        TicketError.InvalidInput or TicketError.InvalidAssignee => Error(StatusCodes.Status400BadRequest, SupportTokens.ErrorInvalid),
        TicketError.QuotaExceeded => Error(StatusCodes.Status429TooManyRequests, "quota_exceeded"),
        TicketError.Cooldown => Error(StatusCodes.Status429TooManyRequests, "cooldown"),
        TicketError.InvalidTransition => Error(StatusCodes.Status409Conflict, "invalid_transition"),
        TicketError.Closed => Error(StatusCodes.Status409Conflict, "closed"),
        TicketError.Duplicate => Error(StatusCodes.Status409Conflict, "duplicate"),
        TicketError.Conflict => Error(StatusCodes.Status409Conflict, "conflict"),
        TicketError.Disabled => Error(StatusCodes.Status403Forbidden, "disabled"),
        _ => Error(StatusCodes.Status400BadRequest, SupportTokens.ErrorRefused),
    };
}
