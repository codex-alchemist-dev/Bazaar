using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Trust;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Vault.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Constellation.MemoryInbox;

internal sealed record InboxError(string Error, string? Detail = null);

internal sealed record InboxItemDto(Guid Id, string AgentId, string Op, string Kind, string Path, string Title, string Status, bool Tainted, string Reason, DateTimeOffset CreatedAt, string? DecidedBy, string? DecisionNote);

internal sealed record InboxItemDetailDto(InboxItemDto Item, string ProposedText, string? CurrentText, string Label);

internal sealed record InboxListDto(IReadOnlyList<InboxItemDto> Items);

internal sealed record PromoteRequest(string? Tier);

internal sealed record RejectRequest(string? Reason);

internal sealed record DecisionDto(string Outcome);

internal sealed record EraseRequest(string? AgentId, string[]? Paths, string? EpisodesBefore, bool? All);

internal sealed record EraseResponse(string Status, int Notes, int InboxItems, int Skipped, string? CommitSha, string? Detail);

[JsonSerializable(typeof(InboxError))]
[JsonSerializable(typeof(InboxListDto))]
[JsonSerializable(typeof(InboxItemDetailDto))]
[JsonSerializable(typeof(PromoteRequest))]
[JsonSerializable(typeof(RejectRequest))]
[JsonSerializable(typeof(DecisionDto))]
[JsonSerializable(typeof(EraseRequest))]
[JsonSerializable(typeof(EraseResponse))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
internal sealed partial class MemoryInboxJson : JsonSerializerContext;

/// <summary>
/// The owner's memory review and erase routes (docs/design/08-memory-system.md sections 7.4 and 7.6, PROPOSED). Owner only: any other principal gets 403.
/// <c>GET /memory/inbox</c>, <c>GET /memory/inbox/{id}</c>, <c>POST /memory/inbox/{id}/promote</c>, <c>POST /memory/inbox/{id}/reject</c>, <c>POST /memory/erase</c>.
/// </summary>
public static class MemoryInboxRoutes
{
    private const int _maxBodyBytes = 16 * 1024;

    /// <summary>Maps the routes behind <paramref name="guard"/>.</summary>
    public static IEndpointRouteBuilder MapBazaarMemoryInbox(this IEndpointRouteBuilder app, Func<RouteHandlerBuilder, RouteHandlerBuilder> guard)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(guard);
        guard(app.MapGet("/memory/inbox", (Func<HttpContext, Task<IResult>>)ListAsync));
        guard(app.MapGet("/memory/inbox/{id:guid}", (Func<HttpContext, Guid, Task<IResult>>)ShowAsync));
        guard(app.MapPost("/memory/inbox/{id:guid}/promote", (Func<HttpContext, Guid, Task<IResult>>)PromoteAsync));
        guard(app.MapPost("/memory/inbox/{id:guid}/reject", (Func<HttpContext, Guid, Task<IResult>>)RejectAsync));
        guard(app.MapPost("/memory/erase", (Func<HttpContext, Task<IResult>>)EraseAsync));
        return app;
    }

    private static async Task<IResult> ListAsync(HttpContext http)
    {
        var (owner, refusal) = await RequireOwnerAsync(http).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        var services = http.RequestServices;
        if (services.GetService<IMemoryInboxStore>() is not { } store || services.GetService<InboxService>() is not { } inbox)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var options = services.GetService<MemoryInboxOptions>() ?? new MemoryInboxOptions();
        await inbox.ExpireAsync(options.ExpireDays, http.RequestAborted).ConfigureAwait(false);
        var agent = http.Request.Query["agent"].ToString();
        InboxStatus? status = Enum.TryParse<InboxStatus>(http.Request.Query["status"].ToString(), true, out var s) ? s : null;
        var limit = int.TryParse(http.Request.Query["limit"], out var l) ? l : 50;
        var items = await store.ListAsync(agent.Length > 0 ? agent : null, status, limit, http.RequestAborted).ConfigureAwait(false);
        return Results.Json(new InboxListDto([.. items.Select(Dto)]), MemoryInboxJson.Default.InboxListDto);
    }

    private static async Task<IResult> ShowAsync(HttpContext http, Guid id)
    {
        var (owner, refusal) = await RequireOwnerAsync(http).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        var services = http.RequestServices;
        if (services.GetService<IMemoryInboxStore>() is not { } store || services.GetService<IMemoryVault>() is not { } vault)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var item = await store.GetAsync(id, http.RequestAborted).ConfigureAwait(false);
        if (item is null)
        {
            return Error(StatusCodes.Status404NotFound, "not_found");
        }

        var current = VaultPath.TryParse(item.TargetPath, out var path) ? await vault.ReadNoteAsync(path, http.RequestAborted).ConfigureAwait(false) : null;
        return Results.Json(
            new InboxItemDetailDto(Dto(item), item.NoteText, current, "Proposed by the dreaming model, untrusted. Nothing here is written until the owner promotes it."),
            MemoryInboxJson.Default.InboxItemDetailDto);
    }

    private static async Task<IResult> PromoteAsync(HttpContext http, Guid id)
    {
        var (owner, refusal) = await RequireOwnerAsync(http).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        if (http.RequestServices.GetService<InboxService>() is not { } inbox)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var body = await ReadAsync(http, MemoryInboxJson.Default.PromoteRequest).ConfigureAwait(false);
        var tier = (body?.Tier ?? "T2").ToUpperInvariant() switch
        {
            "T2" => MemoryTier.AgentVerified,
            "T3" => MemoryTier.OwnerPromoted,
            _ => (MemoryTier?)null,
        };
        if (tier is null)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request", "tier must be T2 or T3");
        }

        return Decision(await inbox.PromoteAsync(id, tier.Value, owner!.Id.ToString("D"), http.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> RejectAsync(HttpContext http, Guid id)
    {
        var (owner, refusal) = await RequireOwnerAsync(http).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        if (http.RequestServices.GetService<InboxService>() is not { } inbox)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var body = await ReadAsync(http, MemoryInboxJson.Default.RejectRequest).ConfigureAwait(false);
        return Decision(await inbox.RejectAsync(id, body?.Reason, owner!.Id.ToString("D"), http.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> EraseAsync(HttpContext http)
    {
        var (owner, refusal) = await RequireOwnerAsync(http).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        if (http.RequestServices.GetService<MemoryEraser>() is not { } eraser)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var body = await ReadAsync(http, MemoryInboxJson.Default.EraseRequest).ConfigureAwait(false);
        if (body is null || !Guid.TryParse(body.AgentId, out var agent))
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request", "agentId is required");
        }

        DateOnly? before = null;
        if (body.EpisodesBefore is { Length: > 0 } text)
        {
            if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
            {
                return Error(StatusCodes.Status400BadRequest, "bad_request", "episodesBefore must be yyyy-MM-dd");
            }

            before = date;
        }

        var result = await eraser.EraseAsync(new EraseOrder(agent, body.Paths, before, body.All == true), owner!.Id.ToString("D"), http.RequestAborted).ConfigureAwait(false);
        var status = result.Status switch
        {
            EraseStatus.Erased => StatusCodes.Status200OK,
            EraseStatus.BadOrder => StatusCodes.Status400BadRequest,
            EraseStatus.CommitFailed => StatusCodes.Status502BadGateway,
            _ => StatusCodes.Status409Conflict,
        };
        return Results.Json(new EraseResponse(result.Status.ToString().ToLowerInvariant(), result.Notes, result.InboxItems, result.Skipped, result.CommitSha, result.Detail), MemoryInboxJson.Default.EraseResponse, statusCode: status);
    }

    private static IResult Decision(InboxDecisionOutcome outcome) => outcome switch
    {
        InboxDecisionOutcome.Done => Results.Json(new DecisionDto("done"), MemoryInboxJson.Default.DecisionDto),
        InboxDecisionOutcome.NotFound => Error(StatusCodes.Status404NotFound, "not_found"),
        InboxDecisionOutcome.NotPending => Error(StatusCodes.Status409Conflict, "not_pending"),
        InboxDecisionOutcome.Stale => Error(StatusCodes.Status409Conflict, "stale", "The note it was based on changed; nothing was written."),
        _ => Error(StatusCodes.Status502BadGateway, "commit_failed"),
    };

    private static InboxItemDto Dto(InboxItem i) => new(
        i.Id, i.AgentId, i.Op.ToString().ToLowerInvariant(), i.Kind == InboxKind.FailureLesson ? "failure_lesson" : "patch", i.TargetPath, i.Title,
        i.Status.ToString().ToLowerInvariant(), i.Tainted, i.Reason, i.CreatedAt, i.DecidedBy, i.DecisionNote);

    private static async Task<(Bazaar.Server.Wire.Connection.PrincipalRef? Owner, IResult? Refusal)> RequireOwnerAsync(HttpContext http)
    {
        var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(http).ConfigureAwait(false);
        if (failure is not null)
        {
            return (null, failure);
        }

        return principal is { Kind: "owner" } ? (principal, null) : (null, Error(StatusCodes.Status403Forbidden, "forbidden"));
    }

    private static async Task<T?> ReadAsync<T>(HttpContext http, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
        where T : class
    {
        var buffer = new byte[_maxBodyBytes + 1];
        var read = 0;
        int n;
        while (read < buffer.Length && (n = await http.Request.Body.ReadAsync(buffer.AsMemory(read), http.RequestAborted).ConfigureAwait(false)) > 0)
        {
            read += n;
        }

        if (read is 0 or > _maxBodyBytes)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(buffer.AsSpan(0, read), info);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IResult Error(int status, string code, string? detail = null) => Results.Json(new InboxError(code, detail), MemoryInboxJson.Default.InboxError, statusCode: status);
}
