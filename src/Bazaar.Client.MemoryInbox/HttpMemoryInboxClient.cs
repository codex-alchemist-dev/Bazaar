using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Client.Abstractions.Server;

namespace Bazaar.Client.MemoryInbox;

internal sealed record InboxItemReply(Guid Id, string AgentId, string Op, string Kind, string Path, string Title, string Status, bool Tainted, string Reason, DateTimeOffset CreatedAt, string? DecidedBy, string? DecisionNote);

internal sealed record InboxListReply(InboxItemReply[]? Items);

internal sealed record InboxDetailReply(InboxItemReply Item, string ProposedText, string? CurrentText, string? Label);

internal sealed record InboxPromoteBody(string Tier);

internal sealed record InboxRejectBody(string? Reason);

internal sealed record InboxEraseBody(string AgentId, string[]? Paths, string? EpisodesBefore, bool? All);

/// <summary>Either an error body (<c>error</c>, <c>detail</c>) or an erase answer (<c>status</c> and counts); the server sends one or the other.</summary>
internal sealed record InboxAnswer(string? Error, string? Detail, string? Status, int Notes, int InboxItems, int Skipped, string? CommitSha);

/// <summary>Source-generated JSON for the memory inbox routes.</summary>
[JsonSerializable(typeof(InboxListReply))]
[JsonSerializable(typeof(InboxDetailReply))]
[JsonSerializable(typeof(InboxPromoteBody))]
[JsonSerializable(typeof(InboxRejectBody))]
[JsonSerializable(typeof(InboxEraseBody))]
[JsonSerializable(typeof(InboxAnswer))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
internal sealed partial class MemoryInboxJsonContext : JsonSerializerContext;

/// <summary>
/// The owner-only memory inbox routes over HTTP (docs/design/08-memory-system.md sections 7.4, 7.6 and 7.7, PROPOSED), with the same bearer link as the
/// other pane clients. A transport failure is <see cref="InboxCallStatus.Unavailable"/>; nothing is retried.
/// </summary>
public sealed class HttpMemoryInboxClient(HttpClient http, Func<string?> credential) : IMemoryInboxPort
{
    /// <summary>Creates a client bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests.</summary>
    public static HttpMemoryInboxClient Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new HttpMemoryInboxClient(endpoint.CreateHttpClient(handler), () => endpoint.Credential);
    }

    /// <inheritdoc />
    public async Task<InboxResult<IReadOnlyList<InboxItemInfo>>> ListAsync(string? agentId, string? status, int limit, CancellationToken cancellationToken)
    {
        var query = new List<string> { "limit=" + Math.Clamp(limit, 1, 200).ToString(System.Globalization.CultureInfo.InvariantCulture) };
        if (!string.IsNullOrEmpty(agentId))
        {
            query.Add("agent=" + Uri.EscapeDataString(agentId));
        }

        if (!string.IsNullOrEmpty(status))
        {
            query.Add("status=" + Uri.EscapeDataString(status));
        }

        var (code, reply) = await GetAsync("memory/inbox?" + string.Join('&', query), MemoryInboxJsonContext.Default.InboxListReply, cancellationToken).ConfigureAwait(false);
        if (code != InboxCallStatus.Ok)
        {
            return new(code);
        }

        if (reply!.Items is null || reply.Items.Any(i => i is null))
        {
            return new(InboxCallStatus.Unavailable);
        }

        return new(InboxCallStatus.Ok, [.. reply.Items.Select(ToInfo)]);
    }

    /// <inheritdoc />
    public async Task<InboxResult<InboxItemDetail>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var (code, reply) = await GetAsync("memory/inbox/" + id.ToString("D"), MemoryInboxJsonContext.Default.InboxDetailReply, cancellationToken).ConfigureAwait(false);
        if (code != InboxCallStatus.Ok)
        {
            return new(code);
        }

        if (reply!.Item is null || reply.ProposedText is null)
        {
            return new(InboxCallStatus.Unavailable);
        }

        return new(InboxCallStatus.Ok, new InboxItemDetail(ToInfo(reply.Item), reply.ProposedText, reply.CurrentText, reply.Label ?? ""));
    }

    /// <inheritdoc />
    public async Task<InboxCallStatus> PromoteAsync(Guid id, string tier, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tier);
        return (await SendAsync(HttpMethod.Post, "memory/inbox/" + id.ToString("D") + "/promote",
            JsonContent.Create(new InboxPromoteBody(tier), MemoryInboxJsonContext.Default.InboxPromoteBody), cancellationToken).ConfigureAwait(false)).Status;
    }

    /// <inheritdoc />
    public async Task<InboxCallStatus> RejectAsync(Guid id, string? reason, CancellationToken cancellationToken) =>
        (await SendAsync(HttpMethod.Post, "memory/inbox/" + id.ToString("D") + "/reject",
            JsonContent.Create(new InboxRejectBody(string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()), MemoryInboxJsonContext.Default.InboxRejectBody), cancellationToken).ConfigureAwait(false)).Status;

    /// <inheritdoc />
    public async Task<EraseOutcome> EraseAsync(EraseOrderInput order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        var body = new InboxEraseBody(
            order.AgentId,
            order.Paths is null ? null : [.. order.Paths],
            order.EpisodesBefore?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            order.All ? true : null);
        var (status, answer) = await SendAsync(HttpMethod.Post, "memory/erase", JsonContent.Create(body, MemoryInboxJsonContext.Default.InboxEraseBody), cancellationToken).ConfigureAwait(false);
        if (answer?.Status is { } text && status is InboxCallStatus.Ok or InboxCallStatus.BadRequest or InboxCallStatus.Unavailable or InboxCallStatus.CommitFailed or InboxCallStatus.NotPending or InboxCallStatus.Stale)
        {
            var mapped = text switch
            {
                "erased" => InboxCallStatus.Ok,
                "badorder" => InboxCallStatus.BadRequest,
                "held" => InboxCallStatus.Held,
                "toomany" => InboxCallStatus.TooMany,
                "commitfailed" => InboxCallStatus.CommitFailed,
                _ => InboxCallStatus.Unavailable,
            };
            return new(mapped, answer.Notes, answer.InboxItems, answer.Skipped, answer.CommitSha, answer.Detail);
        }

        return new(status == InboxCallStatus.Ok ? InboxCallStatus.Unavailable : status, 0, 0, 0, null, answer?.Detail);
    }

    private static InboxItemInfo ToInfo(InboxItemReply r) =>
        new(r.Id, r.AgentId, r.Op, r.Kind, r.Path, r.Title, r.Status, r.Tainted, r.Reason, r.CreatedAt, r.DecidedBy, r.DecisionNote);

    private async Task<(InboxCallStatus Status, T? Value)> GetAsync<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using var request = Authorized(new HttpRequestMessage(HttpMethod.Get, path));
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return ((await StatusOfAsync(response, cancellationToken).ConfigureAwait(false)).Status, null);
            }

            var value = await response.Content.ReadFromJsonAsync(info, cancellationToken).ConfigureAwait(false);
            return value is null ? (InboxCallStatus.Unavailable, null) : (InboxCallStatus.Ok, value);
        }
        catch (Exception exception) when (IsTransport(exception, cancellationToken))
        {
            return (InboxCallStatus.Unavailable, null);
        }
    }

    private async Task<(InboxCallStatus Status, InboxAnswer? Answer)> SendAsync(HttpMethod method, string path, HttpContent content, CancellationToken cancellationToken)
    {
        try
        {
            using var request = Authorized(new HttpRequestMessage(method, path) { Content = content });
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return await StatusOfAsync(response, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsTransport(exception, cancellationToken))
        {
            return (InboxCallStatus.Unavailable, null);
        }
    }

    /// <summary>Maps an answer. The inbox routes send <c>{"error": code}</c> on a refusal; a 404 without one means the routes are not mapped.</summary>
    internal static async Task<(InboxCallStatus Status, InboxAnswer? Answer)> StatusOfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        InboxAnswer? answer = null;
        try
        {
            if (response.Content.Headers.ContentType?.MediaType == "application/json")
            {
                answer = await response.Content.ReadFromJsonAsync(MemoryInboxJsonContext.Default.InboxAnswer, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (JsonException)
        {
            answer = null;
        }

        if (response.IsSuccessStatusCode)
        {
            return (InboxCallStatus.Ok, answer);
        }

        var code = answer?.Error;
        var status = (response.StatusCode, code) switch
        {
            (HttpStatusCode.NotFound, "not_found") => InboxCallStatus.NotFound,
            (HttpStatusCode.NotFound, _) => InboxCallStatus.NotServed,
            (HttpStatusCode.Conflict, "stale") => InboxCallStatus.Stale,
            (HttpStatusCode.Conflict, "not_pending") => InboxCallStatus.NotPending,
            (HttpStatusCode.Conflict, _) => InboxCallStatus.Unavailable,
            (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, _) => InboxCallStatus.NotOwner,
            (HttpStatusCode.BadRequest, _) => InboxCallStatus.BadRequest,
            (HttpStatusCode.BadGateway, _) => InboxCallStatus.CommitFailed,
            _ => InboxCallStatus.Unavailable,
        };
        return (status, answer);
    }

    private static bool IsTransport(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested;

    private HttpRequestMessage Authorized(HttpRequestMessage request)
    {
        if (credential() is { Length: > 0 } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }
}
