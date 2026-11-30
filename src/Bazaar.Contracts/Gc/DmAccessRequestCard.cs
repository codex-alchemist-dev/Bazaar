using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bazaar.Contracts.Gc;

/// <summary>
/// One DM access request as a client card shows it (docs/design/01-gc-data-model.md, DM owner-read flow). Served by the DM access
/// routes (<see cref="DmAccessRoutes"/>), which stay PROPOSED until the owner decides the request details.
/// </summary>
/// <param name="Id">Request id.</param>
/// <param name="GcId">The DM the request is for.</param>
/// <param name="Requester">The principal asking to read it.</param>
/// <param name="Status"><c>pending</c>, <c>approved</c>, <c>denied</c> or <c>revoked</c>.</param>
/// <param name="CreatedAt">When the request was made.</param>
/// <param name="DecidedBy">The principal that decided it, or null while pending.</param>
/// <param name="DecidedSeq">Seq of the decision's <c>system</c> event: a grant reads forward from here. Null while pending.</param>
public sealed record DmAccessRequestCard(
    Guid Id,
    Guid GcId,
    Guid Requester,
    string Status,
    DateTimeOffset CreatedAt,
    Guid? DecidedBy = null,
    long? DecidedSeq = null);

/// <summary>The body the DM access routes answer with: the flow's outcome and the request or requests it touched.</summary>
/// <param name="Outcome">The flow's outcome in snake case, such as <c>requested</c>, <c>already_pending</c> or <c>granted</c>.</param>
/// <param name="Requests">The request the call touched, or the pending list.</param>
public sealed record DmAccessReply(string Outcome, IReadOnlyList<DmAccessRequestCard> Requests);

/// <summary>JSON context for the DM access contracts (web defaults, camelCase), usable by both ends without reflection.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(DmAccessReply))]
[JsonSerializable(typeof(DmAccessRequestCard))]
public sealed partial class DmAccessJsonContext : JsonSerializerContext;

/// <summary>Paths of the DM access routes [PROPOSED]. The caller is the authenticated principal; the server takes its kind from the session, never from the body.</summary>
public static class DmAccessRoutes
{
    /// <summary>Route template for the request routes (the <c>gcId</c> segment is the DM).</summary>
    public const string RequestsTemplate = "/gc/{gcId}/dm-access/requests";

    /// <summary><c>POST</c> files a request for the DM; <c>GET</c> lists its pending requests for an approver.</summary>
    public static string Requests(Guid gcId) => $"/gc/{gcId:D}/dm-access/requests";

    /// <summary><c>POST</c> approves a pending request.</summary>
    public static string Approve(Guid gcId, Guid requestId) => $"{Requests(gcId)}/{requestId:D}/approve";

    /// <summary><c>POST</c> denies a pending request.</summary>
    public static string Deny(Guid gcId, Guid requestId) => $"{Requests(gcId)}/{requestId:D}/deny";

    /// <summary><c>POST</c> revokes an approved request.</summary>
    public static string Revoke(Guid gcId, Guid requestId) => $"{Requests(gcId)}/{requestId:D}/revoke";
}
