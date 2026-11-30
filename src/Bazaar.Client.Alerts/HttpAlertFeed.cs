using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Contracts.Alerts;

namespace Bazaar.Client.Alerts;

/// <summary>
/// Reads and acts on alerts over the authenticated HTTP connection (docs/design/96 sections 5 and 7). A 404 or 503 on the list means the
/// server has no alerts module, which the pane treats as "leave me out". Nothing is cached on the device.
/// </summary>
public sealed class HttpAlertFeed(HttpClient http, Func<string?> credential) : IAlertFeed
{
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <summary>Creates a feed bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests.</summary>
    public static HttpAlertFeed Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new HttpAlertFeed(endpoint.CreateHttpClient(handler), () => endpoint.Credential);
    }

    public async ValueTask<AlertFeedSnapshot> ListAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var request = Authorized(new HttpRequestMessage(HttpMethod.Get, AlertRoutes.List));
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable:
                    return AlertFeedSnapshot.Of(AlertFeedStatus.ModuleAbsent);
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    return AlertFeedSnapshot.Of(AlertFeedStatus.Forbidden);
            }

            if (!response.IsSuccessStatusCode)
            {
                return AlertFeedSnapshot.Of(AlertFeedStatus.Unreachable);
            }

            var rows = await response.Content.ReadFromJsonAsync(AlertContractsJsonContext.Default.AlertDtoArray, cancellationToken).ConfigureAwait(false);
            return new AlertFeedSnapshot(AlertFeedStatus.Available, rows ?? []);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or TaskCanceledException)
        {
            return AlertFeedSnapshot.Of(AlertFeedStatus.Unreachable);
        }
    }

    public ValueTask<AlertActionResult> AcknowledgeAsync(Guid alertId, CancellationToken cancellationToken) =>
        PostAsync(AlertRoutes.Acknowledge(alertId), null, cancellationToken);

    public ValueTask<AlertActionResult> SnoozeAsync(Guid alertId, DateTimeOffset until, CancellationToken cancellationToken) =>
        PostAsync(AlertRoutes.Snooze(alertId), JsonContent.Create(new AlertSnoozeDto(until), AlertContractsJsonContext.Default.AlertSnoozeDto), cancellationToken);

    public ValueTask<AlertActionResult> ResolveAsync(Guid alertId, CancellationToken cancellationToken) =>
        PostAsync(AlertRoutes.Resolve(alertId), null, cancellationToken);

    private async ValueTask<AlertActionResult> PostAsync(string path, HttpContent? body, CancellationToken cancellationToken)
    {
        try
        {
            using var request = Authorized(new HttpRequestMessage(HttpMethod.Post, path) { Content = body });
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized:
                    return new AlertActionResult(AlertActionOutcome.Forbidden);
                case HttpStatusCode.NotFound:
                    return new AlertActionResult(AlertActionOutcome.NotFound);
                case HttpStatusCode.Conflict or HttpStatusCode.BadRequest:
                    return new AlertActionResult(AlertActionOutcome.Refused);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new AlertActionResult(AlertActionOutcome.Unavailable);
            }

            var alert = await response.Content.ReadFromJsonAsync(AlertContractsJsonContext.Default.AlertDto, cancellationToken).ConfigureAwait(false);
            return alert is null ? new AlertActionResult(AlertActionOutcome.Unavailable) : new AlertActionResult(AlertActionOutcome.Done, alert);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or TaskCanceledException)
        {
            return new AlertActionResult(AlertActionOutcome.Unavailable);
        }
        finally
        {
            body?.Dispose();
        }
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
