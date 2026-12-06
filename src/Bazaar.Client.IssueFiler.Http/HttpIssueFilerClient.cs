using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Contracts.IssueFiler;

namespace Bazaar.Client.IssueFiler.Http;

/// <summary>
/// The Issue Filer pane's server link (docs/design/70 section 12, Holds view): the <c>/api/issuefiler/v1</c> routes over the authenticated
/// connection with the bearer credential. It implements <see cref="IIssueFilerPort"/> and never throws for a server problem. Every server
/// reply carries an <see cref="IssueFilerReplyDto"/> body, also on a refusal, so the outcome comes from the body; a missing or unreadable
/// body falls back to the status (403 denied, 404 not found, anything else unavailable). The decide routes send no body: the decider is
/// the signed-in caller.
/// </summary>
public sealed class HttpIssueFilerClient(HttpClient http, Func<string?> credential) : IIssueFilerPort
{
    private static readonly IssueFilerJsonContext _json = IssueFilerJsonContext.Default;

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <summary>Creates a client bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests.</summary>
    public static HttpIssueFilerClient Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new HttpIssueFilerClient(endpoint.CreateHttpClient(handler), () => endpoint.Credential);
    }

    public async ValueTask<IssueFilerResult> ListHoldsAsync(CancellationToken cancellationToken)
    {
        var result = await SendAsync(HttpMethod.Get, IssueFilerRoutes.Holds, cancellationToken).ConfigureAwait(false);

        // A listing that says ok but carries no list is a server problem, not an empty queue.
        return result.Outcome == IssueFilerOutcome.Ok && result.Holds is null ? new IssueFilerResult(IssueFilerOutcome.Unavailable, null, result.Detail) : result;
    }

    public ValueTask<IssueFilerResult> ApproveAsync(Guid holdId, CancellationToken cancellationToken) =>
        new(SendAsync(HttpMethod.Post, IssueFilerRoutes.Approve(holdId), cancellationToken));

    public ValueTask<IssueFilerResult> RejectAsync(Guid holdId, CancellationToken cancellationToken) =>
        new(SendAsync(HttpMethod.Post, IssueFilerRoutes.Reject(holdId), cancellationToken));

    private async Task<IssueFilerResult> SendAsync(HttpMethod method, string path, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(method, path);
            if (_credential() is { Length: > 0 } token)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            IssueFilerReplyDto? body = null;
            try
            {
                body = await response.Content.ReadFromJsonAsync(_json.IssueFilerReplyDto, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                // Not an Issue Filer reply (a proxy page, say): the status decides below.
            }

            return body is null
                ? new IssueFilerResult(FromStatus(response.StatusCode))
                : new IssueFilerResult(FromName(body.Outcome), body.Holds is null ? null : [.. body.Holds.Select(Hold)], body.Detail);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return new IssueFilerResult(IssueFilerOutcome.Unavailable);
        }
    }

    private static IssueFilerOutcome FromName(string name) => name switch
    {
        IssueFilerOutcomes.Ok => IssueFilerOutcome.Ok,
        IssueFilerOutcomes.Filed => IssueFilerOutcome.Filed,
        IssueFilerOutcomes.Adopted => IssueFilerOutcome.Adopted,
        IssueFilerOutcomes.Rejected => IssueFilerOutcome.Rejected,
        IssueFilerOutcomes.Denied => IssueFilerOutcome.Denied,
        IssueFilerOutcomes.NotFound => IssueFilerOutcome.NotFound,
        IssueFilerOutcomes.Deferred => IssueFilerOutcome.Deferred,
        IssueFilerOutcomes.Failed => IssueFilerOutcome.Failed,
        _ => IssueFilerOutcome.Unavailable,
    };

    private static IssueFilerOutcome FromStatus(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Forbidden => IssueFilerOutcome.Denied,
        HttpStatusCode.NotFound => IssueFilerOutcome.NotFound,
        _ => IssueFilerOutcome.Unavailable,
    };

    private static HoldInfo Hold(IssueHoldDto h) =>
        new(h.HoldId, h.Title, h.Body, h.Labels ?? [], h.SignalKind, h.ScopeKind, h.ScopeId, h.Reason, h.CreatedAt, h.ExpiresAt);
}
