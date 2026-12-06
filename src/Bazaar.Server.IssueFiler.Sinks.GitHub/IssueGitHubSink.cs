using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Bazaar.Server.IssueFiler.Sinks.GitHub;

/// <summary>
/// Supplies a short-lived GitHub App installation token for one repository. The host implements this over <c>IGitHubTokenProvider</c>
/// (doc 21, doc 14), so this project never holds a private key or caches a token (doc 70 section 4).
/// </summary>
public interface IIssueGitHubTokenSource
{
    /// <summary>Returns a token that can write issues in <paramref name="destination"/> (<c>owner/name</c>).</summary>
    ValueTask<string> GetTokenAsync(string destination, CancellationToken ct);
}

/// <summary>
/// The GitHub issue sink (doc 70 section 5, <c>issue-filer-sink-github</c>). It creates, comments on, reopens and closes issues, finds an
/// issue by its hidden marker, and reads live state. It knows nothing about consent, rate limits or dedupe. Expected failures come back
/// as data (<see cref="SinkResult"/>), never as exceptions.
/// </summary>
public sealed class IssueGitHubSink(HttpClient http, IIssueGitHubTokenSource tokens) : IIssueSink
{
    /// <summary>The sink id.</summary>
    public const string Id = "issue-filer-sink-github";

    /// <summary>The API version header sent with every call.</summary>
    public const string ApiVersion = "2022-11-28";

    /// <inheritdoc />
    public string SinkId => Id;

    /// <inheritdoc />
    public IssueSinkCapabilities Capabilities =>
        IssueSinkCapabilities.Create | IssueSinkCapabilities.Comment | IssueSinkCapabilities.Close | IssueSinkCapabilities.Reopen
        | IssueSinkCapabilities.FindByMarker | IssueSinkCapabilities.ReadState;

    /// <inheritdoc />
    public async ValueTask<SinkResult> CreateAsync(SinkTarget target, RenderedIssue issue, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(issue);
        if (!TryRepo(target.Destination, out var repo))
        {
            return Bad();
        }

        var (response, failure) = await SendAsync(HttpMethod.Post, $"{repo}/issues", target.Destination, Json(w =>
        {
            w.WriteString("title", issue.Title);
            w.WriteString("body", issue.Body);
            w.WriteStartArray("labels");
            foreach (var label in issue.Labels)
            {
                w.WriteStringValue(label);
            }

            w.WriteEndArray();
        }), ct).ConfigureAwait(false);
        if (response is null)
        {
            return SinkResult.Fail(failure!);
        }

        using (response)
        {
            using var doc = await ReadAsync(response, ct).ConfigureAwait(false);
            var number = doc.RootElement.GetProperty("number").GetInt64().ToString(CultureInfo.InvariantCulture);
            var url = doc.RootElement.TryGetProperty("html_url", out var u) ? u.GetString() : null;
            return SinkResult.Success(new SinkRef(Id, target.Destination, number, url));
        }
    }

    /// <inheritdoc />
    public async ValueTask<SinkResult> CommentAsync(SinkRef issue, string body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(issue);
        ArgumentException.ThrowIfNullOrEmpty(body);
        if (!TryIssuePath(issue, out var path))
        {
            return Bad();
        }

        var (response, failure) = await SendAsync(HttpMethod.Post, $"{path}/comments", issue.Destination, Json(w => w.WriteString("body", body)), ct).ConfigureAwait(false);
        response?.Dispose();
        return response is null ? SinkResult.Fail(failure!) : SinkResult.Success(issue);
    }

    /// <inheritdoc />
    public async ValueTask<SinkResult> ReopenAsync(SinkRef issue, string comment, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(issue);
        if (!TryIssuePath(issue, out var path))
        {
            return Bad();
        }

        var (patch, failure) = await SendAsync(HttpMethod.Patch, path, issue.Destination, Json(w => w.WriteString("state", "open")), ct).ConfigureAwait(false);
        patch?.Dispose();
        if (patch is null)
        {
            return SinkResult.Fail(failure!);
        }

        return string.IsNullOrEmpty(comment) ? SinkResult.Success(issue) : await CommentAsync(issue, comment, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<SinkResult> CloseAsync(SinkRef issue, CloseReason reason, string? comment, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(issue);
        if (!TryIssuePath(issue, out var path))
        {
            return Bad();
        }

        var stateReason = reason switch
        {
            CloseReason.Fixed => "completed",
            CloseReason.Duplicate => "duplicate",
            _ => "not_planned",
        };
        var (patch, failure) = await SendAsync(HttpMethod.Patch, path, issue.Destination, Json(w =>
        {
            w.WriteString("state", "closed");
            w.WriteString("state_reason", stateReason);
        }), ct).ConfigureAwait(false);
        patch?.Dispose();
        if (patch is null)
        {
            return SinkResult.Fail(failure!);
        }

        return string.IsNullOrEmpty(comment) ? SinkResult.Success(issue) : await CommentAsync(issue, comment, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<SinkRef?> FindByMarkerAsync(SinkTarget target, string marker, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrEmpty(marker);
        if (!TryRepo(target.Destination, out _))
        {
            return null;
        }

        var inner = marker.Replace("<!--", string.Empty, StringComparison.Ordinal).Replace("-->", string.Empty, StringComparison.Ordinal).Trim().Replace("\"", string.Empty, StringComparison.Ordinal);
        var query = Uri.EscapeDataString($"\"{inner}\" repo:{target.Destination} in:body type:issue");
        var (response, _) = await SendAsync(HttpMethod.Get, $"search/issues?q={query}&per_page=1", target.Destination, null, ct).ConfigureAwait(false);
        if (response is null)
        {
            return null;
        }

        using (response)
        {
            using var doc = await ReadAsync(response, ct).ConfigureAwait(false);
            var items = doc.RootElement.GetProperty("items");
            if (items.GetArrayLength() == 0)
            {
                return null;
            }

            var first = items[0];
            return new SinkRef(Id, target.Destination, first.GetProperty("number").GetInt64().ToString(CultureInfo.InvariantCulture), first.TryGetProperty("html_url", out var u) ? u.GetString() : null);
        }
    }

    /// <inheritdoc />
    public async ValueTask<SinkIssueState> ReadStateAsync(SinkRef issue, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(issue);
        var now = DateTimeOffset.UtcNow;
        if (!TryIssuePath(issue, out var path))
        {
            return new SinkIssueState(false, true, [], now);
        }

        var (response, failure) = await SendAsync(HttpMethod.Get, path, issue.Destination, null, ct).ConfigureAwait(false);
        if (response is null)
        {
            // Not found or gone means deleted. Anything else (rate limit, outage) must not be read as a state: the caller retries.
            return failure!.Code == "not_found" ? new SinkIssueState(false, true, [], now) : throw new HttpRequestException($"GitHub issue read failed: {failure.Code}.");
        }

        bool open;
        using (response)
        {
            using var doc = await ReadAsync(response, ct).ConfigureAwait(false);
            open = string.Equals(doc.RootElement.GetProperty("state").GetString(), "open", StringComparison.Ordinal);
        }

        var fixes = new List<string>();
        var (timeline, _) = await SendAsync(HttpMethod.Get, $"{path}/timeline?per_page=100", issue.Destination, null, ct).ConfigureAwait(false);
        if (timeline is not null)
        {
            using (timeline)
            {
                using var doc = await ReadAsync(timeline, ct).ConfigureAwait(false);
                foreach (var ev in doc.RootElement.EnumerateArray())
                {
                    if (ev.TryGetProperty("event", out var kind) && kind.GetString() == "cross-referenced"
                        && ev.TryGetProperty("source", out var source) && source.TryGetProperty("issue", out var src)
                        && src.TryGetProperty("pull_request", out _) && src.TryGetProperty("number", out var number))
                    {
                        fixes.Add(number.GetInt64().ToString(CultureInfo.InvariantCulture));
                    }
                }
            }
        }

        return new SinkIssueState(open, false, fixes, now);
    }

    private static SinkResult Bad() => SinkResult.Fail(new SinkFailure("bad_destination", "The destination must be owner/name and the issue id a number.", false, null));

    private static bool TryRepo(string destination, out string path)
    {
        path = string.Empty;
        var parts = destination.Split('/');
        if (parts.Length != 2 || parts.Any(p => p.Length == 0 || p.All(c => c == '.') || p.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))))
        {
            return false;
        }

        path = $"repos/{parts[0]}/{parts[1]}";
        return true;
    }

    private static bool TryIssuePath(SinkRef issue, out string path)
    {
        path = string.Empty;
        if (!TryRepo(issue.Destination, out var repo) || !long.TryParse(issue.ExternalId, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1)
        {
            return false;
        }

        path = $"{repo}/issues/{number.ToString(CultureInfo.InvariantCulture)}";
        return true;
    }

    private static StringContent Json(Action<Utf8JsonWriter> write)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            write(w);
            w.WriteEndObject();
        }

        return new StringContent(Encoding.UTF8.GetString(ms.ToArray()), Encoding.UTF8, "application/json");
    }

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }

    private async Task<(HttpResponseMessage? Response, SinkFailure? Failure)> SendAsync(HttpMethod method, string path, string destination, HttpContent? content, CancellationToken ct)
    {
        string token;
        try
        {
            token = await tokens.GetTokenAsync(destination, ct).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A token failure is a sink failure, reported as data and retried by the core.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return (null, new SinkFailure("token_unavailable", "No GitHub token could be minted.", true, null));
        }

        using var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", ApiVersion);
        request.Headers.UserAgent.ParseAdd("Bazaar-IssueFiler/1");

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return (null, new SinkFailure("network", "GitHub could not be reached.", true, null));
        }

        if (response.IsSuccessStatusCode)
        {
            return (response, null);
        }

        var failure = Classify(response);
        response.Dispose();
        return (null, failure);
    }

    private static SinkFailure Classify(HttpResponseMessage response)
    {
        var status = response.StatusCode;
        var retryAfter = response.Headers.RetryAfter?.Delta;
        if (retryAfter is null && response.Headers.RetryAfter?.Date is { } date)
        {
            retryAfter = date - DateTimeOffset.UtcNow;
        }

        var exhausted = response.Headers.TryGetValues("x-ratelimit-remaining", out var left) && left.FirstOrDefault() == "0";
        if (status == HttpStatusCode.TooManyRequests || (status == HttpStatusCode.Forbidden && (retryAfter is not null || exhausted)))
        {
            return new SinkFailure("rate_limited", "GitHub rate limit.", true, retryAfter ?? TimeSpan.FromMinutes(1));
        }

        return status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new SinkFailure("forbidden", "GitHub refused the token or the repository.", false, null),
            HttpStatusCode.NotFound or HttpStatusCode.Gone => new SinkFailure("not_found", "The repository or issue was not found.", false, null),
            HttpStatusCode.UnprocessableEntity => new SinkFailure("invalid", "GitHub rejected the request.", false, null),
            >= HttpStatusCode.InternalServerError => new SinkFailure("server_error", "GitHub had a server error.", true, retryAfter),
            _ => new SinkFailure("http_" + ((int)status).ToString(CultureInfo.InvariantCulture), "GitHub answered an unexpected status.", false, null),
        };
    }
}
