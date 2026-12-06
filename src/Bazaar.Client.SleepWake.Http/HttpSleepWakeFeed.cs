using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Contracts.Monitor;

namespace Bazaar.Client.SleepWake.Http;

/// <summary>
/// The sleep-wake sub-view's server link (docs/design/75 section 5.3): <c>GET /api/sleepwake/v1/state</c> and the force-wake and
/// sleep-now actions over the authenticated connection with the bearer credential. It never throws for a server problem. A read maps 403 to
/// denied, 404 to module absent, anything else to unavailable. An action takes its outcome from the reply body, which also carries the
/// guard's reason on a refusal; with no readable body the status decides. The server audits both actions with the viewer as actor.
/// </summary>
public sealed class HttpSleepWakeFeed(HttpClient http, Func<string?> credential) : ISleepWakeFeed
{
    private static readonly MonitorJsonContext _json = MonitorJsonContext.Default;

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <summary>Creates a feed bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests.</summary>
    public static HttpSleepWakeFeed Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new HttpSleepWakeFeed(endpoint.CreateHttpClient(handler), () => endpoint.Credential);
    }

    public async ValueTask<SleepRead> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var request = Request(HttpMethod.Get, SleepWakeRoutes.State, null);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var dto = await response.Content.ReadFromJsonAsync(_json.SleepSnapshotDto, cancellationToken).ConfigureAwait(false);
                return dto is null
                    ? new SleepRead(SleepOutcome.Unavailable)
                    : new SleepRead(SleepOutcome.Ok, new SleepSnapshot([.. dto.Rows.Select(Row)], dto.CanForce, dto.ReadAt));
            }

            return new SleepRead(response.StatusCode switch
            {
                HttpStatusCode.Forbidden => SleepOutcome.Denied,
                HttpStatusCode.NotFound => SleepOutcome.ModuleAbsent,
                _ => SleepOutcome.Unavailable,
            });
        }
        catch (Exception ex) when (IsTransport(ex, cancellationToken))
        {
            return new SleepRead(SleepOutcome.Unavailable);
        }
    }

    public ValueTask<SleepActionResult> ForceWakeAsync(string serviceId, string reason, CancellationToken cancellationToken) =>
        ActAsync(SleepWakeRoutes.ForceWake(serviceId), serviceId, reason, cancellationToken);

    public ValueTask<SleepActionResult> SleepNowAsync(string serviceId, string reason, CancellationToken cancellationToken) =>
        ActAsync(SleepWakeRoutes.SleepNow(serviceId), serviceId, reason, cancellationToken);

    private async ValueTask<SleepActionResult> ActAsync(string path, string serviceId, string reason, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(serviceId);
        try
        {
            using var content = JsonContent.Create(new SleepActionRequestDto(reason), _json.SleepActionRequestDto);
            using var request = Request(HttpMethod.Post, path, content);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            SleepActionReplyDto? reply = null;
            try
            {
                reply = await response.Content.ReadFromJsonAsync(_json.SleepActionReplyDto, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                // Not an action reply (a proxy page, say): the status decides below.
            }

            return reply is null
                ? new SleepActionResult(response.StatusCode switch
                {
                    HttpStatusCode.OK => SleepOutcome.Unavailable,
                    HttpStatusCode.Forbidden => SleepOutcome.Denied,
                    HttpStatusCode.NotFound => SleepOutcome.ModuleAbsent,
                    _ => SleepOutcome.Unavailable,
                })
                : new SleepActionResult(OutcomeOf(reply.Outcome), reply.Reason);
        }
        catch (Exception ex) when (IsTransport(ex, cancellationToken))
        {
            return new SleepActionResult(SleepOutcome.Unavailable);
        }
    }

    private HttpRequestMessage Request(HttpMethod method, string path, HttpContent? content)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (_credential() is { Length: > 0 } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    private static bool IsTransport(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException or JsonException or NotSupportedException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested);

    private static SleepOutcome OutcomeOf(string name) => name switch
    {
        MonitorOutcomes.Ok => SleepOutcome.Ok,
        MonitorOutcomes.Denied => SleepOutcome.Denied,
        MonitorOutcomes.Refused => SleepOutcome.Refused,
        MonitorOutcomes.Failed => SleepOutcome.Failed,
        _ => SleepOutcome.Unavailable,
    };

    private static SleepRow Row(SleepRowDto r) => new(r.ServiceId, Policy(r.Policy), State(r.State), r.LastActivityAt, r.NextWakeAt, r.WakesLastHour, r.Reason);

    // A policy the client does not know is treated as never, so no action is offered that the server might not allow.
    private static SleepPolicyKind Policy(string token) => token switch
    {
        "idle_timeout" => SleepPolicyKind.IdleTimeout,
        "scheduled_only" => SleepPolicyKind.ScheduledOnly,
        _ => SleepPolicyKind.Never,
    };

    private static SleepStateKind State(string token) => token switch
    {
        "running" => SleepStateKind.Running,
        "draining" => SleepStateKind.Draining,
        "sleeping" => SleepStateKind.Sleeping,
        "waking" => SleepStateKind.Waking,
        "failed" => SleepStateKind.Failed,
        _ => SleepStateKind.NeverSleeps,
    };
}
