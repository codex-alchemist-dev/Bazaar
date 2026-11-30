using System.Net.Http.Headers;
using System.Net.Http.Json;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Contracts.Restore;

namespace Bazaar.Client.Backup.Http;

/// <summary>
/// The restore wizard's server link (doc 33 "Restore rules", doc 48 sections 6 and 7): <c>POST /restore/start</c>,
/// <c>GET /restore/{id}</c> and <c>POST /restore/{id}/confirm-writes</c> over the authenticated connection with the bearer credential.
/// A refused call throws <see cref="RestoreSourceException"/> carrying the server's fixed code; the exception never holds the request.
/// </summary>
public sealed class HttpRestoreWizardClient(HttpClient http, Func<string?> credential) : IRestoreWizardSource
{
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <summary>Creates a client bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests.</summary>
    public static HttpRestoreWizardClient Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var http = handler is null ? endpoint.CreateHttpClient() : new HttpClient(handler) { BaseAddress = endpoint.BaseAddress };
        return new HttpRestoreWizardClient(http, () => endpoint.Credential);
    }

    /// <inheritdoc />
    public async ValueTask<RestoreStatusDto> StartAsync(RestoreStartDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var message = Authorized(new HttpRequestMessage(HttpMethod.Post, RestoreRoutes.Start)
        {
            Content = JsonContent.Create(request, RestoreContractsJsonContext.Default.RestoreStartDto),
        });
        return await SendAsync(message, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<RestoreStatusDto> GetStateAsync(string restoreId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(restoreId);
        using var message = Authorized(new HttpRequestMessage(HttpMethod.Get, RestoreRoutes.Status(restoreId)));
        return await SendAsync(message, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<RestoreStatusDto> ConfirmWritesAsync(string restoreId, RestoreConfirmWritesDto confirmation, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(restoreId);
        ArgumentNullException.ThrowIfNull(confirmation);
        using var message = Authorized(new HttpRequestMessage(HttpMethod.Post, RestoreRoutes.ConfirmWrites(restoreId))
        {
            Content = JsonContent.Create(confirmation, RestoreContractsJsonContext.Default.RestoreConfirmWritesDto),
        });
        return await SendAsync(message, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<RestoreStatusDto> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        using var response = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            var status = await response.Content.ReadFromJsonAsync(RestoreContractsJsonContext.Default.RestoreStatusDto, cancellationToken).ConfigureAwait(false);
            return status ?? throw new RestoreSourceException((int)response.StatusCode, "malformed_reply");
        }

        RestoreErrorDto? error = null;
        try
        {
            error = await response.Content.ReadFromJsonAsync(RestoreContractsJsonContext.Default.RestoreErrorDto, cancellationToken).ConfigureAwait(false);
        }
        catch (System.Text.Json.JsonException)
        {
        }

        throw new RestoreSourceException((int)response.StatusCode, error?.Error is { Length: > 0 } code ? code : "unknown");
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
