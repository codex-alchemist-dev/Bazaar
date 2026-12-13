using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// A stand-in for the GitLab REST v4 API and git host (doc 52, doc 21 "GitLab credentials"), on https because the GitLab adapter refuses any other base
/// address (the token travels in a header). It serves the merge request search, create, read, pipeline and squash-merge calls the neutral forge provider and
/// merge executor make, and <c>git http-backend</c> for bare repositories under <c>&lt;gitRoot&gt;/&lt;group path&gt;/&lt;project&gt;.git</c> (nested groups
/// work), so a real push from the host's git transport lands in a real repository. Only the tokens it was given are accepted, in <c>PRIVATE-TOKEN</c> for the
/// API and as the Basic password for git. It keeps every request, with the token it carried, so a test can assert which credential made which call.
/// </summary>
public sealed class StubGitLabServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly string _gitRoot;
    private readonly HashSet<string> _tokens;
    private readonly ConcurrentQueue<StubGitLabRequest> _requests = new();
    private readonly ConcurrentQueue<string> _gitAuthorizations = new();
    private readonly ConcurrentDictionary<int, JsonObject> _merges = new();
    private int _nextIid = 6;

    private StubGitLabServer(WebApplication app, string gitRoot, HashSet<string> tokens, int port)
    {
        _app = app;
        _gitRoot = gitRoot;
        _tokens = tokens;
        Port = port;
    }

    public int Port { get; }

    /// <summary>The https base address to give <c>GitLabOptions.BaseUrl</c>.</summary>
    public Uri BaseAddress => new($"https://127.0.0.1:{Port}/");

    public IReadOnlyCollection<StubGitLabRequest> Requests => _requests.ToArray();

    /// <summary>The Authorization header of every git smart-HTTP request, in order.</summary>
    public IReadOnlyCollection<string> GitAuthorizations => _gitAuthorizations.ToArray();

    /// <summary>The squash commit the stub made for each merged merge request iid.</summary>
    public ConcurrentDictionary<int, string> MergedBy { get; } = new();

    /// <summary>The bare repository served for a full project path such as <c>group/sub/project</c>.</summary>
    public string BareRepoPath(string projectPath) => Path.Combine(_gitRoot, projectPath.Replace('/', Path.DirectorySeparatorChar) + ".git");

    /// <summary>A handler for the adapter's <see cref="HttpClient"/> that trusts only this stub's certificate.</summary>
    public static HttpMessageHandler CreateTrustingHandler() => new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert is not null && cert.GetCertHashString() == StubGitHubServer._sharedCertificate.Value.GetCertHashString(),
    };

    public static async Task<StubGitLabServer> StartAsync(string gitRoot, params string[] acceptedTokens)
    {
        var certificate = StubGitHubServer._sharedCertificate.Value;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, o =>
        {
            o.Protocols = HttpProtocols.Http1;
            o.UseHttps(certificate);
        }));
        var app = builder.Build();
        var holder = new StubGitLabServer[1];

        // The API: projects/{id}/... where {id} is the URL-encoded full path (group%2Fsub%2Fproject).
        app.Map("/api/v4/projects/{id}/{**rest}", async (HttpContext http, string id, string? rest) => await holder[0].ApiAsync(http, Uri.UnescapeDataString(id), rest ?? string.Empty));

        // Git smart HTTP for any path that contains ".git/".
        app.Map("/{**path}", async (HttpContext http, string? path) =>
        {
            var self = holder[0];
            var marker = (path ?? string.Empty).IndexOf(".git/", StringComparison.Ordinal);
            if (marker < 0)
            {
                http.Response.StatusCode = 404;
                return;
            }

            await StubGitHubServer.ServeGitBackendAsync(http, self._gitRoot, null, self._gitAuthorizations, "/" + path, "stub-gitlab", self.AcceptsBasicPassword);
        });

        await app.StartAsync();
        var stub = new StubGitLabServer(app, gitRoot, [.. acceptedTokens], new Uri(app.Urls.First()).Port);
        holder[0] = stub;
        return stub;
    }

    private bool AcceptsBasicPassword(string? password) => password is not null && _tokens.Contains(password);

    private async Task ApiAsync(HttpContext http, string project, string rest)
    {
        string? body = null;
        if (http.Request.ContentLength > 0 || http.Request.Method is "POST" or "PUT")
        {
            using var reader = new StreamReader(http.Request.Body);
            body = await reader.ReadToEndAsync();
        }

        var token = http.Request.Headers["PRIVATE-TOKEN"].ToString();
        _requests.Enqueue(new StubGitLabRequest(http.Request.Method, project, rest + http.Request.QueryString, token, body));
        if (!_tokens.Contains(token))
        {
            http.Response.StatusCode = 401;
            await http.Response.WriteAsync("{\"message\":\"401 Unauthorized\"}");
            return;
        }

        var bare = BareRepoPath(project);
        var method = http.Request.Method;
        if (rest == "merge_requests" && method == "GET")
        {
            var source = http.Request.Query["source_branch"].ToString();
            var open = _merges.OrderBy(m => m.Key).Select(m => m.Value)
                .Where(m => m["state"]!.GetValue<string>() == "opened" && (source.Length == 0 || m["source_branch"]!.GetValue<string>() == source))
                .Select(m => WithLiveSha(bare, m)).ToList();
            await Json(http, new JsonArray([.. open.Select(o => (JsonNode)o)]).ToJsonString());
            return;
        }

        if (rest == "merge_requests" && method == "POST")
        {
            using var doc = JsonDocument.Parse(body!);
            var iid = Interlocked.Increment(ref _nextIid);
            var mr = new JsonObject
            {
                ["iid"] = iid,
                ["title"] = doc.RootElement.GetProperty("title").GetString(),
                ["description"] = doc.RootElement.GetProperty("description").GetString(),
                ["state"] = "opened",
                ["draft"] = doc.RootElement.GetProperty("title").GetString()!.StartsWith("Draft:", StringComparison.Ordinal),
                ["author"] = new JsonObject { ["username"] = "agent-1" },
                ["source_branch"] = doc.RootElement.GetProperty("source_branch").GetString(),
                ["target_branch"] = doc.RootElement.GetProperty("target_branch").GetString(),
                ["updated_at"] = DateTimeOffset.UtcNow.ToString("O"),
                ["web_url"] = $"https://gitlab.example/{project}/-/merge_requests/{iid}",
            };
            _merges[iid] = mr;
            http.Response.StatusCode = 201;
            await Json(http, WithLiveSha(bare, mr).ToJsonString());
            return;
        }

        var parts = rest.Split('/');
        if (parts.Length >= 2 && parts[0] == "merge_requests" && int.TryParse(parts[1], out var number) && _merges.TryGetValue(number, out var existing))
        {
            var tail = string.Join('/', parts.Skip(2));
            if (tail.Length == 0 && method == "GET")
            {
                await Json(http, WithLiveSha(bare, existing).ToJsonString());
                return;
            }

            if (tail == "pipelines" && method == "GET")
            {
                await Json(http, $"[{{\"id\":7,\"sha\":\"{WithLiveSha(bare, existing)["sha"]}\"}}]");
                return;
            }

            if (tail == "merge" && method == "PUT")
            {
                using var doc = JsonDocument.Parse(body!);
                var live = WithLiveSha(bare, existing);
                if (!string.Equals(doc.RootElement.GetProperty("sha").GetString(), live["sha"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase))
                {
                    http.Response.StatusCode = 409;
                    await Json(http, "{\"message\":\"SHA does not match HEAD of source branch\"}");
                    return;
                }

                var message = doc.RootElement.GetProperty("squash_commit_message").GetString()!;
                var tree = StubGitHubServer.RunGit(bare, null, "rev-parse", "--verify", "refs/heads/" + existing["source_branch"] + "^{tree}").Trim();
                var parent = StubGitHubServer.RunGit(bare, null, "rev-parse", "--verify", "refs/heads/" + existing["target_branch"]).Trim();
                var commit = StubGitHubServer.RunGit(bare, message, "commit-tree", tree, "-p", parent).Trim();
                StubGitHubServer.RunGit(bare, null, "update-ref", "refs/heads/" + existing["target_branch"], commit, parent);
                MergedBy[number] = commit;
                existing["state"] = "merged";
                await Json(http, WithLiveSha(bare, existing).ToJsonString());
                return;
            }
        }

        if (rest == "pipelines/7/jobs" && method == "GET")
        {
            await Json(http, "[{\"name\":\"ci\",\"status\":\"success\",\"web_url\":\"https://gitlab.example/ci/7\"}]");
            return;
        }

        http.Response.StatusCode = 404;
        await Json(http, "{\"message\":\"404 Not Found\"}");
    }

    private static JsonObject WithLiveSha(string bare, JsonObject mr)
    {
        var copy = (JsonObject)JsonNode.Parse(mr.ToJsonString())!;
        copy["sha"] = StubGitHubServer.RunGit(bare, null, "rev-parse", "--verify", "refs/heads/" + mr["source_branch"]).Trim();
        return copy;
    }

    private static async Task Json(HttpContext http, string json)
    {
        http.Response.ContentType = "application/json";
        await http.Response.WriteAsync(json);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>One API call the adapter made to the stub GitLab, with the token it carried.</summary>
public sealed record StubGitLabRequest(string Method, string Project, string PathAndQuery, string Token, string? Body);
