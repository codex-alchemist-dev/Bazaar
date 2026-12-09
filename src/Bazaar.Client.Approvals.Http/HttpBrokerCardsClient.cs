using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Approvals.Broker;

namespace Bazaar.Client.Approvals.Http;

/// <summary>
/// The server link of the credential broker cards (doc 48 section 10, PROPOSED): the grant apply route and the manual GitHub App
/// key upload routes, all owner-only. Answers are mapped to result enums from the status code alone; no server text is shown, and
/// the PEM is only ever the request body: it is not logged, stored or echoed, and no exception carries it.
/// </summary>
public sealed class HttpBrokerCardsClient(HttpClient http, Func<string?> credential) : IGrantApplySender, IGitHubAppKeyUploadClient
{
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <summary>Creates a client bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests.</summary>
    public static HttpBrokerCardsClient Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new HttpBrokerCardsClient(endpoint.CreateHttpClient(handler), () => endpoint.Credential);
    }

    public async ValueTask<GrantApplyResult> ApplyAsync(Guid approvalId, GrantScopeDetails grant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grant);
        var body = new ApplyGrantScopeBody(approvalId, new GrantScopeBody(
            grant.AgentId, grant.Service, grant.CredentialKind, grant.InstallationId, [.. grant.Repositories],
            grant.Permissions.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal)));
        using var request = Authorized(new HttpRequestMessage(HttpMethod.Post, BrokerCardRoutes.ApplyGrant)
        {
            Content = JsonContent.Create(body, BrokerCardsJsonContext.Default.ApplyGrantScopeBody),
        });
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return response.StatusCode switch
        {
            HttpStatusCode.NoContent or HttpStatusCode.OK => GrantApplyResult.Granted,
            HttpStatusCode.BadRequest => GrantApplyResult.Invalid,
            HttpStatusCode.Forbidden => GrantApplyResult.Refused,
            HttpStatusCode.NotFound => GrantApplyResult.NotFound,
            HttpStatusCode.Conflict => GrantApplyResult.AlreadyUsed,
            HttpStatusCode.Gone => GrantApplyResult.Expired,
            _ => GrantApplyResult.Unavailable,
        };
    }

    public async ValueTask<IReadOnlyList<string>> ListPendingAsync(CancellationToken cancellationToken)
    {
        using var request = Authorized(new HttpRequestMessage(HttpMethod.Get, BrokerCardRoutes.PendingKeys));
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync(BrokerCardsJsonContext.Default.PendingKeyUploadsBody, cancellationToken).ConfigureAwait(false);
        return body?.Agents ?? [];
    }

    public async ValueTask<KeyUploadResult> UploadAsync(string agentId, string privateKeyPem, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(agentId);
        ArgumentException.ThrowIfNullOrEmpty(privateKeyPem);
        using var request = Authorized(new HttpRequestMessage(HttpMethod.Post, BrokerCardRoutes.UploadKey(agentId))
        {
            Content = JsonContent.Create(new GitHubAppKeyBody(privateKeyPem), BrokerCardsJsonContext.Default.GitHubAppKeyBody),
        });
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return response.StatusCode switch
        {
            HttpStatusCode.OK or HttpStatusCode.NoContent => KeyUploadResult.Stored,
            HttpStatusCode.BadRequest => KeyUploadResult.InvalidKey,
            HttpStatusCode.Conflict => KeyUploadResult.KeyUnchanged,
            HttpStatusCode.NotFound => KeyUploadResult.NotPending,
            HttpStatusCode.RequestEntityTooLarge => KeyUploadResult.TooLarge,
            HttpStatusCode.Forbidden => KeyUploadResult.Forbidden,
            HttpStatusCode.ServiceUnavailable => KeyUploadResult.Unavailable,
            _ => KeyUploadResult.Failed,
        };
    }

    private HttpRequestMessage Authorized(HttpRequestMessage request)
    {
        var token = _credential();
        if (!string.IsNullOrEmpty(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }
}
