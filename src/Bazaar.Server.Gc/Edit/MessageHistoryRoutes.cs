using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Model;
using Bazaar.Server.Gc.Read;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Gc.Edit;

/// <summary>
/// The host's authentication wrapper: runs the handler with the caller's id and principal kind (<c>owner</c>, <c>human</c>,
/// <c>agent</c>), or answers the refusal (401, 403, 429) itself. The host passes it so this module never references Bazaar.Server.
/// </summary>
public delegate Task<IResult> GcHttpGuard(HttpContext http, Func<HttpContext, Guid, string, Task<IResult>> run);

/// <summary>One version in the history reply.</summary>
/// <param name="VersionNo">Version number, starting at 1.</param>
/// <param name="Text">Full text of the version.</param>
/// <param name="EditedAt">When this version was written.</param>
/// <param name="EditorId">Principal who wrote this version.</param>
public sealed record MessageVersionDto(int VersionNo, string Text, DateTimeOffset EditedAt, Guid EditorId);

/// <summary>Reply of <c>GET /gc/{gcId}/messages/{messageId}/versions</c>: versions oldest to newest.</summary>
/// <param name="GcId">The group chat.</param>
/// <param name="MessageId">The message.</param>
/// <param name="Edited">True when there is more than one version.</param>
/// <param name="Versions">Every version the viewer may see, oldest first.</param>
public sealed record MessageVersionsReply(Guid GcId, Guid MessageId, bool Edited, IReadOnlyList<MessageVersionDto> Versions);

/// <summary>Source-generated JSON for the history reply (camelCase).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MessageVersionsReply))]
internal sealed partial class MessageHistoryJson : JsonSerializerContext;

/// <summary>
/// <c>GET /gc/{gcId}/messages/{messageId}/versions</c> (doc 02, message version history route). The host guard answers 401, 403 and
/// 429 first. The viewer then needs a read grant on the GC through <see cref="IGcReadAccess"/> (a member, or the owner reading any
/// GC including DMs, doc 01), else 403. A message the viewer's grant window does not reach, or that does not exist, is 404. The
/// versions come back oldest to newest after <see cref="MessageHistoryReader"/> has checked the chain.
/// </summary>
public static class MessageHistoryRoutes
{
    public static IEndpointRouteBuilder MapGcMessageHistory(this IEndpointRouteBuilder app, GcHttpGuard guarded)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(guarded);

        app.MapGet("/gc/{gcId:guid}/messages/{messageId:guid}/versions", async (HttpContext http, Guid gcId, Guid messageId) =>
        {
            var result = await guarded(http, (h, viewerId, kind) => ReadAsync(h, gcId, messageId, viewerId, kind)).ConfigureAwait(false);
            await result.ExecuteAsync(http).ConfigureAwait(false);
        });
        return app;
    }

    private static async Task<IResult> ReadAsync(HttpContext http, Guid gcId, Guid messageId, Guid viewerId, string kind)
    {
        var services = http.RequestServices;
        var principalKind = kind switch
        {
            "owner" => PrincipalKind.Owner,
            "agent" => PrincipalKind.Agent,
            _ => PrincipalKind.Human,
        };

        var grant = await services.GetRequiredService<IGcReadAccess>()
            .GetGrantAsync(gcId, new GcPrincipal(viewerId, principalKind, string.Empty), http.RequestAborted).ConfigureAwait(false);
        if (!grant.Allowed)
            return Error(StatusCodes.Status403Forbidden, "forbidden");

        var stored = await services.GetRequiredService<IGcMessageVersionSource>()
            .ListVersionsAsync(gcId, messageId, http.RequestAborted).ConfigureAwait(false);

        // A viewer who left, or joined a DM by an access grant, sees only the versions inside their window.
        var visible = stored.Where(v => grant.Covers(v.Seq)).ToArray();
        if (visible.Length == 0 || visible.All(v => v.Version != 1))
            return Error(StatusCodes.Status404NotFound, "not_found");

        var result = MessageHistoryReader.GetHistory(visible, new GcViewer(viewerId, principalKind), _ => true);
        if (result is not MessageHistoryFound found)
            return Error(StatusCodes.Status500InternalServerError, "history_corrupt");

        var reply = new MessageVersionsReply(
            gcId,
            messageId,
            found.History.Edited,
            [.. found.History.Versions.Select(v => new MessageVersionDto(v.Version, v.Body, v.CreatedAt, v.EditorId))]);
        return Results.Text(JsonSerializer.Serialize(reply, MessageHistoryJson.Default.MessageVersionsReply), "application/json");
    }

    private static IResult Error(int status, string code) => Results.Text($$"""{"error":"{{code}}"}""", "application/json", statusCode: status);
}
