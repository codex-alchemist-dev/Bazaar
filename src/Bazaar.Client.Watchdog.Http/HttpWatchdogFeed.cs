using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Contracts.Monitor;

namespace Bazaar.Client.Watchdog.Http;

/// <summary>
/// The watchdog sub-view's server link (docs/design/75 section 5.2): <c>GET /api/watchdog/v1/state</c> and <c>/versions</c> over the
/// authenticated connection with the bearer credential. Read-only. It never throws for a server problem: 403 is denied, 404 means the
/// server has no watchdog module, anything else (503 included) or no connection is unavailable. A liveness the client does not know is
/// shown as silent, never as alive.
/// </summary>
public sealed class HttpWatchdogFeed(HttpClient http, Func<string?> credential) : IWatchdogFeed
{
    private static readonly MonitorJsonContext _json = MonitorJsonContext.Default;

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <summary>Creates a feed bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests.</summary>
    public static HttpWatchdogFeed Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new HttpWatchdogFeed(endpoint.CreateHttpClient(handler), () => endpoint.Credential);
    }

    public async ValueTask<WatchdogRead> ReadAsync(CancellationToken cancellationToken)
    {
        var (outcome, state) = await GetAsync(WatchdogRoutes.State, _json.WatchdogStateDto, cancellationToken).ConfigureAwait(false);
        if (outcome != WatchdogOutcome.Ok || state is null)
        {
            return new WatchdogRead(outcome == WatchdogOutcome.Ok ? WatchdogOutcome.Unavailable : outcome);
        }

        // The versions are a second read. If only that read fails the rows still show, with no fleet versions.
        var (_, versions) = await GetAsync(WatchdogRoutes.Versions, _json.WatchdogVersionsDto, cancellationToken).ConfigureAwait(false);
        var fleet = versions is null
            ? new Dictionary<string, IReadOnlyList<string>>()
            : versions.Versions.ToDictionary(p => p.Key, p => p.Value);
        return new WatchdogRead(
            WatchdogOutcome.Ok,
            new WatchdogSnapshot([.. state.Rows.Select(Row)], fleet, state.CheckedAt));
    }

    private async Task<(WatchdogOutcome Outcome, T? Value)> GetAsync<T>(string path, JsonTypeInfo<T> info, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (_credential() is { Length: > 0 } token)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return response.StatusCode switch
            {
                HttpStatusCode.OK => (WatchdogOutcome.Ok, await response.Content.ReadFromJsonAsync(info, cancellationToken).ConfigureAwait(false)),
                HttpStatusCode.Forbidden => (WatchdogOutcome.Denied, null),
                HttpStatusCode.NotFound => (WatchdogOutcome.ModuleAbsent, null),
                _ => (WatchdogOutcome.Unavailable, null),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return (WatchdogOutcome.Unavailable, null);
        }
    }

    private static WatchdogRow Row(WatchdogRowDto r) => new(r.ServiceId, r.InstanceId, Liveness(r.Liveness), r.LastKickAt, r.Version, r.SilentForSeconds, r.TimeoutSeconds, r.Critical);

    private static LivenessKind Liveness(string token) => token switch
    {
        "alive" => LivenessKind.Alive,
        "unseen" => LivenessKind.Unseen,
        "starting" => LivenessKind.Starting,
        "suspended" => LivenessKind.Suspended,
        _ => LivenessKind.Silent,
    };
}
