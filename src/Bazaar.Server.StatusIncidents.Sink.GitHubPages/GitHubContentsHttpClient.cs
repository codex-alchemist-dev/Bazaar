using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Bazaar.Server.StatusIncidents.Sink.GitHubPages;

/// <summary>
/// The contents API of GitHub over an injected <see cref="HttpClient"/> (built by the resilience layer, never here). Only
/// <c>GET</c> and <c>PUT</c> of <c>/repos/{repo}/contents/{path}</c> and <c>GET /repos/{repo}</c> are used. The token goes in the
/// Authorization header of one request and is not stored. Failures become <see cref="SinkHttpException"/> codes without body text.
/// </summary>
public sealed class GitHubContentsHttpClient(HttpClient http) : IGitHubContentsClient
{
    public async ValueTask<string?> GetBlobIdAsync(GitHubPagesOptions target, string path, string token, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, ContentsUrl(target, path) + "?ref=" + Uri.EscapeDataString(target.Branch), token);
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        Check(response);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return json?["sha"]?.GetValue<string>();
    }

    public async ValueTask PutFileAsync(
        GitHubPagesOptions target, string path, ReadOnlyMemory<byte> bytes, string? existingBlobId, string message, string token, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["message"] = message,
            ["content"] = Convert.ToBase64String(bytes.Span),
            ["branch"] = target.Branch,
        };
        if (existingBlobId is not null)
        {
            body["sha"] = existingBlobId;
        }

        using var request = Request(HttpMethod.Put, ContentsUrl(target, path), token);
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        Check(response);
    }

    public async ValueTask<bool> RepositoryReachableAsync(GitHubPagesOptions target, string token, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, $"{target.ApiBase.TrimEnd('/')}/repos/{target.Repository}", token);
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound)
        {
            return false;
        }

        Check(response);
        return true;
    }

    private static string ContentsUrl(GitHubPagesOptions target, string path) =>
        $"{target.ApiBase.TrimEnd('/')}/repos/{target.Repository}/contents/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}";

    private static HttpRequestMessage Request(HttpMethod method, string url, string token)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.UserAgent.ParseAdd("bazaar-status");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return request;
    }

    private static void Check(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        throw new SinkHttpException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "auth",
            HttpStatusCode.NotFound => "not-found",
            HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity => "conflict",
            HttpStatusCode.TooManyRequests => "rate-limit",
            _ => "http-" + (int)response.StatusCode,
        });
    }
}
