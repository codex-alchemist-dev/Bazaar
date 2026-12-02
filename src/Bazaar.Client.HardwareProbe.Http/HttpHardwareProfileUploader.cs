using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Contracts.HardwareProbe;

namespace Bazaar.Client.HardwareProbe.Http;

/// <summary>
/// The hardware probe's server link (docs/design/74 section 5.6): <c>POST /api/hardware/v1/profile</c> over the authenticated connection
/// with the bearer credential. It returns the server's tier report, or null when the server refused or could not be reached, in which case
/// the client keeps the tier it cached. It never throws for a server problem and never sends anything but the profile.
/// </summary>
public sealed class HttpHardwareProfileUploader(HttpClient http, Func<string?> credential) : IHardwareProfileUploader
{
    private static readonly HardwareProbeJsonContext _json = HardwareProbeJsonContext.Default;

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <summary>Creates an uploader bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests.</summary>
    public static HttpHardwareProfileUploader Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new HttpHardwareProfileUploader(endpoint.CreateHttpClient(handler), () => endpoint.Credential);
    }

    public async Task<TierReport?> UploadAsync(HardwareProfileDto profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        try
        {
            using var content = JsonContent.Create(profile, _json.HardwareProfileDto);
            using var request = new HttpRequestMessage(HttpMethod.Post, HardwareProbeRoutes.Profile) { Content = content };
            if (_credential() is { Length: > 0 } token)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.OK
                ? await response.Content.ReadFromJsonAsync(_json.TierReport, cancellationToken).ConfigureAwait(false)
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }
}
