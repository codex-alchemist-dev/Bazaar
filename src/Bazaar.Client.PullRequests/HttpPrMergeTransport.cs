using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bazaar.Contracts.Git;

namespace Bazaar.Client.PullRequests;

/// <summary>
/// <see cref="IPrMergeTransport"/> over an <see cref="HttpClient"/> already bound to the server: it posts the owner-signed
/// <see cref="GitMergeRequestDto"/> to <c>POST /git/{provider}/repos/{owner}/{repo}/prs/{n}/merge</c> (doc 52, the only merge
/// path) and maps the answer. The bearer comes from the head per request. The signature leaves this class only inside the body; it is
/// never logged, and no answer text is kept except the current head of a <c>409</c>. Transport failures and unexpected answers are
/// <see cref="PrMergeOutcome.Unavailable"/>, never thrown, so the card can say the merge may not have happened.
/// </summary>
public sealed partial class HttpPrMergeTransport(HttpClient http, Func<string?> credential) : IPrMergeTransport
{
    private const int _maxBodyBytes = 16 * 1024;

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <inheritdoc />
    public async Task<PrMergeResult> SendAsync(string provider, string repoFullName, long number, GitMergeRequestDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var parts = (repoFullName ?? string.Empty).Split('/');
        if (!_nameRegex.IsMatch(provider ?? string.Empty) || parts.Length != 2 || !_nameRegex.IsMatch(parts[0]) || !_nameRegex.IsMatch(parts[1]) || number < 1)
        {
            return new PrMergeResult(PrMergeOutcome.Unavailable, null, "The pull request is not a valid name.");
        }

        var path = $"git/{Uri.EscapeDataString(provider!)}/repos/{Uri.EscapeDataString(parts[0])}/{Uri.EscapeDataString(parts[1])}/prs/{number.ToString(CultureInfo.InvariantCulture)}/merge";
        var json = JsonSerializer.SerializeToUtf8Bytes(request, GitReadContractsJsonContext.Default.GitMergeRequestDto);

        try
        {
            using var content = new ByteArrayContent(json);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = content };
            if (_credential() is { Length: > 0 } token)
            {
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            switch (status)
            {
                case 200:
                    return new PrMergeResult(PrMergeOutcome.Merged);
                case 403:
                    return new PrMergeResult(PrMergeOutcome.NotApproved);
                case 404:
                    return new PrMergeResult(PrMergeOutcome.NotFound);
                case 429:
                    return new PrMergeResult(PrMergeOutcome.RateLimited);
                case 409:
                    var current = await ReadCurrentHeadAsync(response, cancellationToken).ConfigureAwait(false);
                    return current is null
                        ? new PrMergeResult(PrMergeOutcome.Unavailable, null, "The merge was refused.")
                        : new PrMergeResult(PrMergeOutcome.HeadMoved, current);
                default:
                    return new PrMergeResult(PrMergeOutcome.Unavailable, null, $"The merge may not have happened (HTTP {status.ToString(CultureInfo.InvariantCulture)}).");
            }
        }
        catch (HttpRequestException)
        {
            return new PrMergeResult(PrMergeOutcome.Unavailable, null, "The server could not be reached; the merge may not have happened.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new PrMergeResult(PrMergeOutcome.Unavailable, null, "The server did not answer in time; the merge may not have happened.");
        }
    }

    private static async Task<string?> ReadCurrentHeadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is { } declared && declared > _maxBodyBytes)
        {
            return null;
        }

        try
        {
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (body.Length > _maxBodyBytes)
            {
                return null;
            }

            var head = JsonSerializer.Deserialize(body, GitReadContractsJsonContext.Default.GitHeadMovedDto)?.CurrentHeadSha;
            return head is not null && _shaRegex.IsMatch(head) ? head : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static readonly Regex _nameRegex = NameRegex();
    private static readonly Regex _shaRegex = ShaRegex();

    [GeneratedRegex("^[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex NameRegex();

    [GeneratedRegex("^[0-9a-f]{40}$", RegexOptions.CultureInvariant)]
    private static partial Regex ShaRegex();
}
