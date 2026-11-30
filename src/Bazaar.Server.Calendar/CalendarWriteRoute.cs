using System.Globalization;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Read;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Calendar;

/// <summary>
/// The owner's calendar writes (docs/design/24 section 4, Company Calendar; the write surface follows that section's current
/// PROPOSED text, which the owner has not yet confirmed): <c>POST /company/calendar/events</c> (create),
/// <c>POST /company/calendar/events/{id}/update</c>, <c>POST /company/calendar/events/{id}/confirm</c> and
/// <c>POST /company/calendar/events/{id}/cancel</c>. Owner only: after the host guard passes, the request's
/// <see cref="CalendarViewer"/> must be the company owner, and anyone else gets 403.
/// </summary>
/// <remarks>
/// <para>
/// Bodies are JSON objects of at most 4 KB. Draft fields are <c>kind</c> (<c>vacation</c>, <c>planning</c>, <c>release</c>,
/// <c>freeze</c> or <c>milestone</c>), <c>title</c>, <c>startsAt</c> and <c>endsAt</c> (ISO 8601 instants, end exclusive),
/// <c>allDay</c> (optional, default false), <c>tz</c> (an IANA zone) and the optional <c>agentId</c>, <c>projectId</c> and
/// <c>sourceGcId</c> (GUIDs or null). Visibility is not writable through this route yet. Update, confirm and cancel take
/// <c>expectedVersion</c> (an integer of at least 1). Every write takes <c>noticeGcId</c>, the GUID of the GC the owning service
/// posts its line in. That GC must exist before anything is written; the service posts the line itself after the commit, and this
/// route adds no second line.
/// </para>
/// <para>
/// Answers: <c>201</c> for a created event and <c>200</c> for an applied update, confirm or cancel; <c>422</c> with
/// <c>invalid</c> for a rule refusal (inverted range, unknown zone, illegal transition) or a <c>noticeGcId</c> that names no GC;
/// <c>403</c> with <c>refused</c> when the actor may not make the change; <c>409</c> with <c>conflict</c> for a stale
/// <c>expectedVersion</c>; <c>404</c> with <c>not_found</c> for an unknown event id; <c>400</c> with <c>bad_request</c> for a body
/// or path id that is malformed. Every answer is <c>{outcome, reason, event}</c>, where <c>event</c> is the stored row in the
/// read route's shape (with its title, opened for the owner) plus <c>version</c>, or null. Titles are personal fields (C01):
/// they are opened for the response only and never logged.
/// </para>
/// <para>
/// The guard is the host's (bearer, rate bucket, owner) and must register the request's <see cref="CalendarViewer"/>, so this
/// module never references Bazaar.Server.
/// </para>
/// </remarks>
public static class CalendarWriteRoute
{
    /// <summary>Create route path.</summary>
    public const string CreatePath = "/company/calendar/events";

    /// <summary>Update route path template.</summary>
    public const string UpdatePath = "/company/calendar/events/{id}/update";

    /// <summary>Confirm route path template.</summary>
    public const string ConfirmPath = "/company/calendar/events/{id}/confirm";

    /// <summary>Cancel route path template.</summary>
    public const string CancelPath = "/company/calendar/events/{id}/cancel";

    private const int _maxBodyBytes = 4096;

    /// <summary>Maps the four routes onto <paramref name="routes"/>. Host composition calls it next to the read route.</summary>
    public static IEndpointRouteBuilder MapCompanyCalendarWrites(this IEndpointRouteBuilder routes, Func<HttpContext, ValueTask<IResult?>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);

        // RequestDelegates with the POST method metadata keep the routes free of reflection, so the module stays AOT-safe.
        routes.Map(CreatePath, async http => await (await HandleAsync(http, guard, CreateAsync)).ExecuteAsync(http))
            .WithMetadata(new HttpMethodMetadata(["POST"]));
        routes.Map(UpdatePath, async http => await (await HandleAsync(http, guard, UpdateAsync)).ExecuteAsync(http))
            .WithMetadata(new HttpMethodMetadata(["POST"]));
        routes.Map(ConfirmPath, async http => await (await HandleAsync(http, guard, ConfirmAsync)).ExecuteAsync(http))
            .WithMetadata(new HttpMethodMetadata(["POST"]));
        routes.Map(CancelPath, async http => await (await HandleAsync(http, guard, CancelAsync)).ExecuteAsync(http))
            .WithMetadata(new HttpMethodMetadata(["POST"]));
        return routes;
    }

    private static async Task<IResult> HandleAsync(
        HttpContext http, Func<HttpContext, ValueTask<IResult?>> guard, Func<HttpContext, JsonElement, CalendarActor, Task<IResult>> action)
    {
        var refused = await guard(http);
        if (refused is not null)
        {
            return refused;
        }

        var viewer = http.RequestServices.GetService<CalendarViewer>() ?? CalendarViewer.Anonymous;
        if (!viewer.IsCompanyOwner || viewer.Id == Guid.Empty)
        {
            return Error(StatusCodes.Status403Forbidden, "owner_only");
        }

        var body = await ReadObjectAsync(http.Request, http.RequestAborted);
        return body is null ? Error(StatusCodes.Status400BadRequest, "bad_request") : await action(http, body.Value, new CalendarActor(AuthorKind.Owner, viewer.Id));
    }

    private static async Task<IResult> CreateAsync(HttpContext http, JsonElement body, CalendarActor actor)
    {
        if (!TryReadDraft(body, out var draft) || !TryGuid(body, "noticeGcId", out var noticeGcId))
        {
            return BadRequest();
        }

        return await ApplyAsync(http, noticeGcId, created: true, ct => http.RequestServices.GetRequiredService<ICalendarService>()
            .CreateAsync(draft, actor, noticeGcId, ct));
    }

    private static async Task<IResult> UpdateAsync(HttpContext http, JsonElement body, CalendarActor actor)
    {
        if (!TryId(http, out var id) || !TryVersion(body, out var version) || !TryReadDraft(body, out var draft)
            || !TryGuid(body, "noticeGcId", out var noticeGcId))
        {
            return BadRequest();
        }

        return await ApplyAsync(http, noticeGcId, created: false, ct => http.RequestServices.GetRequiredService<ICalendarService>()
            .UpdateAsync(id, version, draft, actor, noticeGcId, ct));
    }

    private static async Task<IResult> ConfirmAsync(HttpContext http, JsonElement body, CalendarActor actor)
    {
        if (!TryId(http, out var id) || !TryVersion(body, out var version) || !TryGuid(body, "noticeGcId", out var noticeGcId))
        {
            return BadRequest();
        }

        return await ApplyAsync(http, noticeGcId, created: false, ct => http.RequestServices.GetRequiredService<ICalendarService>()
            .ConfirmAsync(id, version, actor, noticeGcId, ct));
    }

    private static async Task<IResult> CancelAsync(HttpContext http, JsonElement body, CalendarActor actor)
    {
        if (!TryId(http, out var id) || !TryVersion(body, out var version) || !TryGuid(body, "noticeGcId", out var noticeGcId))
        {
            return BadRequest();
        }

        return await ApplyAsync(http, noticeGcId, created: false, ct => http.RequestServices.GetRequiredService<ICalendarService>()
            .CancelAsync(id, version, actor, noticeGcId, ct));
    }

    /// <summary>
    /// Checks the notice GC exists, then runs the service call and maps its outcome. The check runs before the call, so a missing
    /// GC writes nothing. The GC log reader answers the existence check; it throws <see cref="GcNotFoundException"/> for an unknown GC.
    /// </summary>
    private static async Task<IResult> ApplyAsync(HttpContext http, Guid noticeGcId, bool created, Func<CancellationToken, Task<CalendarResult>> write)
    {
        var ct = http.RequestAborted;
        var log = http.RequestServices.GetService<IGcLogReader>();
        if (log is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        try
        {
            await log.GetHeadSeqAsync(noticeGcId, ct);
        }
        catch (GcNotFoundException)
        {
            return await OutcomeAsync(http, new CalendarResult(CalendarOutcome.Invalid, Reason: "No group chat has that notice id."), created: false);
        }

        return await OutcomeAsync(http, await write(ct), created);
    }

    /// <summary>Maps a service outcome to its HTTP status and writes the <c>{outcome, reason, event}</c> answer.</summary>
    private static async Task<IResult> OutcomeAsync(HttpContext http, CalendarResult result, bool created)
    {
        var (status, name) = result.Outcome switch
        {
            CalendarOutcome.Applied => (created ? StatusCodes.Status201Created : StatusCodes.Status200OK, "applied"),
            CalendarOutcome.Invalid => (StatusCodes.Status422UnprocessableEntity, "invalid"),
            CalendarOutcome.Refused => (StatusCodes.Status403Forbidden, "refused"),
            CalendarOutcome.Conflict => (StatusCodes.Status409Conflict, "conflict"),
            CalendarOutcome.NotFound => (StatusCodes.Status404NotFound, "not_found"),
            _ => throw new ArgumentOutOfRangeException(nameof(result), result.Outcome, "Unknown calendar outcome."),
        };

        var service = http.RequestServices.GetRequiredService<ICalendarService>();
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("outcome", name);
            if (result.Reason is { } reason)
            {
                json.WriteString("reason", reason);
            }
            else
            {
                json.WriteNull("reason");
            }

            if (result.Event is { } record)
            {
                var title = await service.OpenTitleAsync(record, http.RequestAborted) ?? CalendarReadRoute.ErasedTitle;
                json.WritePropertyName("event");
                CalendarReadRoute.WriteEvent(json, record, title);
            }
            else
            {
                json.WriteNull("event");
            }

            json.WriteEndObject();
        }

        return Results.Text(Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length), "application/json", statusCode: status);
    }

    /// <summary>Reads the draft fields of a body. A missing or wrongly typed field is a bad body; a rule breach is left to the service.</summary>
    private static bool TryReadDraft(JsonElement body, out CalendarDraft draft)
    {
        draft = null!;
        if (!TryKind(body, out var kind) || !TryString(body, "title", out var title) || !TryString(body, "tz", out var tz)
            || !TryInstant(body, "startsAt", out var startsAt) || !TryInstant(body, "endsAt", out var endsAt))
        {
            return false;
        }

        var allDay = false;
        if (body.TryGetProperty("allDay", out var allDayElement) && allDayElement.ValueKind != JsonValueKind.Null)
        {
            if (allDayElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return false;
            }

            allDay = allDayElement.ValueKind == JsonValueKind.True;
        }

        if (!TryOptionalGuid(body, "agentId", out var agentId) || !TryOptionalGuid(body, "projectId", out var projectId)
            || !TryOptionalGuid(body, "sourceGcId", out var sourceGcId))
        {
            return false;
        }

        draft = new CalendarDraft
        {
            Kind = kind,
            Title = title,
            StartsAt = startsAt,
            EndsAt = endsAt,
            AllDay = allDay,
            Tz = tz,
            AgentId = agentId,
            ProjectId = projectId,
            SourceGcId = sourceGcId,
        };
        return true;
    }

    private static bool TryKind(JsonElement body, out CalendarKind kind)
    {
        kind = default;
        if (!TryString(body, "kind", out var text))
        {
            return false;
        }

        foreach (var candidate in Enum.GetValues<CalendarKind>())
        {
            if (CalendarRules.ToSql(candidate) == text)
            {
                kind = candidate;
                return true;
            }
        }

        return false;
    }

    private static bool TryString(JsonElement body, string name, out string value)
    {
        value = string.Empty;
        if (!body.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString() ?? string.Empty;
        return true;
    }

    private static bool TryInstant(JsonElement body, string name, out DateTimeOffset value)
    {
        value = default;
        return TryString(body, name, out var text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out value);
    }

    private static bool TryGuid(JsonElement body, string name, out Guid value)
    {
        value = Guid.Empty;
        return TryString(body, name, out var text) && Guid.TryParse(text, out value) && value != Guid.Empty;
    }

    /// <summary>An optional GUID: absent or null is no id; a string that is not a non-empty GUID is a bad body.</summary>
    private static bool TryOptionalGuid(JsonElement body, string name, out Guid? value)
    {
        value = null;
        if (!body.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String || !Guid.TryParse(element.GetString(), out var id) || id == Guid.Empty)
        {
            return false;
        }

        value = id;
        return true;
    }

    private static bool TryVersion(JsonElement body, out long value)
    {
        value = 0;
        return body.TryGetProperty("expectedVersion", out var element) && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt64(out value) && value >= 1;
    }

    private static bool TryId(HttpContext http, out Guid id)
    {
        id = Guid.Empty;
        return Guid.TryParse(http.GetRouteValue("id") as string, out id) && id != Guid.Empty;
    }

    private static async Task<JsonElement?> ReadObjectAsync(HttpRequest request, CancellationToken ct)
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
            using var document = JsonDocument.Parse(buffer.ToArray());
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IResult BadRequest() => Error(StatusCodes.Status400BadRequest, "bad_request");

    private static IResult Error(int status, string code) => Results.Text($$"""{"error":"{{code}}"}""", "application/json", statusCode: status);
}
