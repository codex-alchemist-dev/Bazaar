using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// A keyless stand-in for the GitHub REST API, on https because the real GitHub adapter refuses any other base address (the token
/// travels in a header). It serves the two calls the draft-PR step makes: search open PRs by head, and create a PR. It keeps every
/// request so a test can assert what the adapter sent. Started with a <c>gitRoot</c> it is also the git remote: the real
/// <c>git http-backend</c> serves bare repositories under <c>&lt;gitRoot&gt;/&lt;owner&gt;/&lt;repo&gt;.git</c> over smart HTTP behind Basic
/// authentication, so a real push from the host's git engine lands in a real repository. It then also answers the pull request, check-run and
/// squash-merge calls the neutral forge provider makes, and a merge writes a real squash commit on the base branch.
/// </summary>
public sealed class StubGitHubServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly X509Certificate2 _certificate;
    private readonly ConcurrentQueue<StubGitHubRequest> _requests = new();
    private readonly ConcurrentDictionary<int, JsonElement> _pulls = new();
    private readonly ConcurrentQueue<string> _gitAuthorizations = new();
    private readonly List<string> _events = [];
    private readonly object _eventsLock = new();
    private int _nextNumber = 100;
    private string? _gitRoot;
    private string? _requiredToken;

    private StubGitHubServer(WebApplication app, X509Certificate2 certificate, int port)
    {
        _app = app;
        _certificate = certificate;
        Port = port;
    }

    public int Port { get; }

    /// <summary>The https base address to give the adapter.</summary>
    public Uri BaseAddress => new($"https://127.0.0.1:{Port}/");

    public IReadOnlyCollection<StubGitHubRequest> Requests => _requests.ToArray();

    /// <summary>The Authorization header of every git smart-HTTP request, in order.</summary>
    public IReadOnlyCollection<string> GitAuthorizations => _gitAuthorizations.ToArray();

    /// <summary>The bare repository served for <paramref name="owner"/>/<paramref name="repo"/>.</summary>
    public string BareRepoPath(string owner, string repo) => Path.Combine(_gitRoot ?? throw new InvalidOperationException("No git root."), owner, repo + ".git");

    /// <summary>A handler for the adapter's <see cref="HttpClient"/> that trusts only this stub's certificate.</summary>
    public HttpMessageHandler CreateTrustingHandler() => new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert is not null && cert.GetCertHashString() == _certificate.GetCertHashString(),
    };

    /// <summary>
    /// One certificate for the whole test process. The native TLS library loads its trust store once, so every stub in a run has to present the
    /// same certificate for a test that pushes through libgit2 to trust it.
    /// </summary>
    internal static readonly Lazy<X509Certificate2> _sharedCertificate = new(CreateCertificate);

    /// <summary>The path of the shared certificate as a PEM file, written once for the process.</summary>
    public static string CertificatePemPath { get; } = Path.Combine(Path.GetTempPath(), "bazaar-e2e-stub-forge-" + Environment.ProcessId + ".pem");

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=stub-github", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        var certificate = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
        File.WriteAllText(CertificatePemPath, certificate.ExportCertificatePem());
        return certificate;
    }

    public static Task<StubGitHubServer> StartAsync() => StartAsync(null, null);

    /// <summary>The installation token the stub hands out and, when it serves git, requires.</summary>
    public const string InstallationToken = "ghs_stub_installation_token_0123456789abcdef";

    /// <summary>Starts the stub. With <paramref name="gitRoot"/> it serves git over smart HTTP; with <paramref name="requiredToken"/> it refuses a git request whose Basic password differs.</summary>
    public static Task<StubGitHubServer> StartAsync(string? gitRoot, string? requiredToken) => StartAsync(gitRoot, requiredToken, 0);

    /// <summary>Starts the stub on a fixed loopback <paramref name="port"/> (0 picks one), for a host in another process that is configured with the address.</summary>
    public static async Task<StubGitHubServer> StartAsync(string? gitRoot, string? requiredToken, int port)
    {
        var certificate = _sharedCertificate.Value;

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port, o =>
        {
            o.Protocols = HttpProtocols.Http1;
            o.UseHttps(certificate);
        }));
        var app = builder.Build();
        var holder = new StubGitHubServer[1];

        app.MapPost("/app/installations/{id:long}/access_tokens", (HttpContext http, long id) =>
        {
            var self = holder[0];
            self.Record(http, null);
            return Results.Text(JsonSerializer.Serialize(new { token = self._requiredToken ?? InstallationToken, expires_at = DateTimeOffset.UtcNow.AddHours(1).ToString("O") }), "application/json", statusCode: 201);
        });

        app.MapGet("/repos/{owner}/{repo}", (HttpContext http, string owner, string repo) =>
        {
            var self = holder[0];
            self.Record(http, null);
            return Results.Text(JsonSerializer.Serialize(new { id = 99, node_id = "R_stub_" + owner + "_" + repo, full_name = owner + "/" + repo, default_branch = "main" }), "application/json");
        });

        app.MapGet("/repos/{owner}/{repo}/events", (HttpContext http, string owner, string repo) =>
        {
            var self = holder[0];
            self.Record(http, null);
            string body;
            lock (self._eventsLock)
            {
                body = "[" + string.Join(",", Enumerable.Reverse(self._events)) + "]";
            }

            return Results.Text(body, "application/json");
        });

        app.MapGet("/repos/{owner}/{repo}/pulls", (HttpContext http, string owner, string repo) =>
        {
            var self = holder[0];
            self.Record(http, null);
            var head = http.Request.Query["head"].ToString();
            var matches = self._pulls.OrderBy(p => p.Key).Select(p => p.Value)
                .Where(p => head.EndsWith(":" + p.GetProperty("head").GetProperty("ref").GetString(), StringComparison.Ordinal))
                .ToList();
            return Results.Text(JsonSerializer.Serialize(matches), "application/json");
        });

        app.MapPost("/repos/{owner}/{repo}/pulls", async (HttpContext http, string owner, string repo) =>
        {
            var self = holder[0];
            using var reader = new StreamReader(http.Request.Body);
            var raw = await reader.ReadToEndAsync();
            self.Record(http, raw);
            using var doc = JsonDocument.Parse(raw);
            var number = Interlocked.Increment(ref self._nextNumber);
            var headRef = doc.RootElement.GetProperty("head").GetString();
            var pull = new
            {
                number,
                node_id = "PR_stub_" + number,
                title = doc.RootElement.GetProperty("title").GetString(),
                state = "open",
                user = new { login = "agent-1[bot]" },
                updated_at = DateTimeOffset.UtcNow.ToString("O"),
                draft = doc.RootElement.GetProperty("draft").GetBoolean(),
                html_url = $"https://github.com/{owner}/{repo}/pull/{number}",
                head = new { @ref = headRef, sha = Convert.ToHexString(RandomNumberGenerator.GetBytes(20)).ToLowerInvariant() },
                @base = new { @ref = doc.RootElement.GetProperty("base").GetString() },
            };
            var json = JsonSerializer.Serialize(pull);
            self._pulls[number] = JsonElement.Parse(json);
            self.AddPullRequestEvent("opened", owner + "/" + repo, number, JsonElement.Parse(json), "agent-1[bot]");
            return Results.Text(json, "application/json", statusCode: 201);
        });


        app.MapGet("/repos/{owner}/{repo}/pulls/{number:int}", (HttpContext http, string owner, string repo, int number) =>
        {
            var self = holder[0];
            self.Record(http, null);
            return self._pulls.TryGetValue(number, out var pull)
                ? Results.Text(self.WithLiveHead(owner, repo, pull), "application/json")
                : Results.NotFound();
        });

        app.MapGet("/repos/{owner}/{repo}/commits/{sha}/check-runs", (HttpContext http, string owner, string repo, string sha) =>
        {
            var self = holder[0];
            self.Record(http, null);
            return Results.Text("{\"total_count\":1,\"check_runs\":[{\"name\":\"ci\",\"status\":\"completed\",\"conclusion\":\"success\"}]}", "application/json");
        });

        app.MapGet("/repos/{owner}/{repo}/commits/{sha}/status", (HttpContext http, string owner, string repo, string sha) =>
        {
            var self = holder[0];
            self.Record(http, null);
            return Results.Text("{\"state\":\"success\",\"statuses\":[]}", "application/json");
        });

        app.MapPut("/repos/{owner}/{repo}/pulls/{number:int}/merge", async (HttpContext http, string owner, string repo, int number) =>
        {
            var self = holder[0];
            using var reader = new StreamReader(http.Request.Body);
            var raw = await reader.ReadToEndAsync();
            self.Record(http, raw);
            if (!self._pulls.TryGetValue(number, out var pull))
            {
                return Results.NotFound();
            }

            using var doc = JsonDocument.Parse(raw);
            var live = JsonElement.Parse(self.WithLiveHead(owner, repo, pull));
            var head = live.GetProperty("head").GetProperty("sha").GetString()!;
            if (!string.Equals(doc.RootElement.GetProperty("sha").GetString(), head, StringComparison.OrdinalIgnoreCase))
            {
                return Results.Text("{\"message\":\"Head branch was modified\"}", "application/json", statusCode: 409);
            }

            var headRef = live.GetProperty("head").GetProperty("ref").GetString()!;
            var baseRef = live.GetProperty("base").GetProperty("ref").GetString()!;
            var title = doc.RootElement.GetProperty("commit_title").GetString()!;
            var message = doc.RootElement.GetProperty("commit_message").GetString() ?? string.Empty;
            var merged = await self.SquashAsync(owner, repo, headRef, baseRef, title + "\n\n" + message);
            self.MergedBy[number] = merged;
            var closed = System.Text.Json.Nodes.JsonNode.Parse(pull.GetRawText())!.AsObject();
            closed["state"] = "closed";
            closed["merged"] = true;
            closed["merged_at"] = DateTimeOffset.UtcNow.ToString("O");
            self._pulls[number] = JsonElement.Parse(closed.ToJsonString());
            self.AddPullRequestEvent("closed", owner + "/" + repo, number, self._pulls[number], "owner");
            return Results.Text(JsonSerializer.Serialize(new { merged = true, sha = merged }), "application/json");
        });

        app.Map("/{owner}/{repo}.git/{**rest}", async (HttpContext http, string owner, string repo, string? rest) =>
        {
            var self = holder[0];
            await self.ServeGitAsync(http, owner, repo, rest ?? string.Empty);
        });

        await app.StartAsync();
        var stub = new StubGitHubServer(app, certificate, new Uri(app.Urls.First()).Port) { _gitRoot = gitRoot, _requiredToken = requiredToken };
        holder[0] = stub;
        return stub;
    }

    /// <summary>Appends a <c>PullRequestEvent</c> to the Events API feed, the way GitHub reports an opened or merged pull request.</summary>
    private void AddPullRequestEvent(string action, string fullName, int number, JsonElement pull, string actor)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(pull.GetRawText())!.AsObject();
        node["updated_at"] = DateTimeOffset.UtcNow.ToString("O");
        node["merged"] = action == "closed";
        var evt = new System.Text.Json.Nodes.JsonObject
        {
            ["id"] = (1_000_000 + _events.Count).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["type"] = "PullRequestEvent",
            ["repo"] = new System.Text.Json.Nodes.JsonObject { ["name"] = fullName },
            ["actor"] = new System.Text.Json.Nodes.JsonObject { ["login"] = actor },
            ["created_at"] = DateTimeOffset.UtcNow.ToString("O"),
            ["payload"] = new System.Text.Json.Nodes.JsonObject { ["action"] = action, ["number"] = number, ["pull_request"] = node },
        };
        lock (_eventsLock)
        {
            _events.Add(evt.ToJsonString());
        }
    }

    /// <summary>Merge commits the stub made, by pull request number.</summary>
    public ConcurrentDictionary<int, string> MergedBy { get; } = new();

    /// <summary>The stored pull request with <c>head.sha</c> read from the real branch tip when a git root is served.</summary>
    private string WithLiveHead(string owner, string repo, JsonElement pull)
    {
        if (_gitRoot is null)
        {
            return pull.GetRawText();
        }

        var headRef = pull.GetProperty("head").GetProperty("ref").GetString()!;
        var sha = RunGit(BareRepoPath(owner, repo), null, "rev-parse", "--verify", "refs/heads/" + headRef).Trim();
        var node = System.Text.Json.Nodes.JsonNode.Parse(pull.GetRawText())!.AsObject();
        node["head"]!["sha"] = sha;
        return node.ToJsonString();
    }

    /// <summary>A squash merge by plumbing: one new commit with the branch's tree and the base tip as its only parent, then the base ref moves.</summary>
    private Task<string> SquashAsync(string owner, string repo, string headRef, string baseRef, string message)
    {
        var bare = BareRepoPath(owner, repo);
        var tree = RunGit(bare, null, "rev-parse", "--verify", "refs/heads/" + headRef + "^{tree}").Trim();
        var parent = RunGit(bare, null, "rev-parse", "--verify", "refs/heads/" + baseRef).Trim();
        var commit = RunGit(bare, message, "commit-tree", tree, "-p", parent).Trim();
        RunGit(bare, null, "update-ref", "refs/heads/" + baseRef, commit, parent);
        return Task.FromResult(commit);
    }

    internal static string RunGit(string dir, string? stdin, params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        info.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_AUTHOR_NAME"] = info.Environment["GIT_COMMITTER_NAME"] = "Stub Forge";
        info.Environment["GIT_AUTHOR_EMAIL"] = info.Environment["GIT_COMMITTER_EMAIL"] = "forge@stub.invalid";
        foreach (var a in args) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        process.StandardInput.Write(stdin ?? string.Empty);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? output : throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {error}");
    }

    /// <summary>Serves one git smart-HTTP request through <c>git http-backend</c> (CGI). Basic auth: the password must be the required token.</summary>
    private Task ServeGitAsync(HttpContext http, string owner, string repo, string rest) =>
        ServeGitBackendAsync(http, _gitRoot, _requiredToken, _gitAuthorizations, $"/{owner}/{repo}.git/{rest}", "stub-github");

    /// <summary>The shared smart-HTTP serving: the stub GitLab serves its nested project paths through the same code.</summary>
    internal static async Task ServeGitBackendAsync(HttpContext http, string? gitRoot, string? requiredToken, ConcurrentQueue<string> authorizations, string pathInfo, string realm, Func<string?, bool>? acceptPassword = null)
    {
        if (gitRoot is null)
        {
            http.Response.StatusCode = 404;
            return;
        }

        var authorization = http.Request.Headers.Authorization.ToString();
        authorizations.Enqueue(authorization);
        var password = TryBasicPassword(authorization);
        if (acceptPassword is not null ? !acceptPassword(password) : requiredToken is not null && password != requiredToken)
        {
            http.Response.StatusCode = 401;
            http.Response.Headers.WWWAuthenticate = $"Basic realm=\"{realm}\"";
            return;
        }

        var info = new ProcessStartInfo("git") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("http-backend");
        var env = info.Environment;
        env["GIT_PROJECT_ROOT"] = gitRoot;
        env["GIT_HTTP_EXPORT_ALL"] = "1";
        env["GIT_CONFIG_GLOBAL"] = "/dev/null";
        env["GIT_CONFIG_NOSYSTEM"] = "1";
        env["REQUEST_METHOD"] = http.Request.Method;
        env["PATH_INFO"] = pathInfo;
        env["QUERY_STRING"] = http.Request.QueryString.Value?.TrimStart('?') ?? string.Empty;
        env["CONTENT_TYPE"] = http.Request.ContentType ?? string.Empty;
        env["REMOTE_USER"] = "x-access-token";
        env["REMOTE_ADDR"] = "127.0.0.1";
        env["GIT_PROTOCOL"] = http.Request.Headers["Git-Protocol"].ToString();
        if (http.Request.Headers.ContentEncoding.ToString() is { Length: > 0 } encoding)
        {
            env["HTTP_CONTENT_ENCODING"] = encoding;
        }

        using var process = Process.Start(info)!;
        var stderr = process.StandardError.ReadToEndAsync();
        await http.Request.Body.CopyToAsync(process.StandardInput.BaseStream);
        process.StandardInput.Close();

        // CGI output: header lines, a blank line, then the body.
        var stdout = process.StandardOutput.BaseStream;
        var headerBytes = new List<byte>();
        var window = 0;
        while (true)
        {
            var b = stdout.ReadByte();
            if (b < 0) break;
            headerBytes.Add((byte)b);
            window = b == '\n' ? window + 1 : (b == '\r' ? window : 0);
            if (window == 2) break;
        }

        foreach (var line in System.Text.Encoding.ASCII.GetString(headerBytes.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var text = line.TrimEnd('\r');
            var colon = text.IndexOf(':');
            if (colon <= 0) continue;
            var name = text[..colon];
            var value = text[(colon + 1)..].Trim();
            if (name.Equals("Status", StringComparison.OrdinalIgnoreCase))
            {
                http.Response.StatusCode = int.Parse(value.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                http.Response.Headers[name] = value;
            }
        }

        await stdout.CopyToAsync(http.Response.Body);
        await process.WaitForExitAsync();
        _ = await stderr;
    }

    internal static string? TryBasicPassword(string authorization)
    {
        if (!authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var decoded = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(authorization[6..]));
            var colon = decoded.IndexOf(':');
            return colon < 0 ? null : decoded[(colon + 1)..];
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private void Record(HttpContext http, string? body) =>
        _requests.Enqueue(new StubGitHubRequest(http.Request.Method, http.Request.Path + http.Request.QueryString, http.Request.Headers.Authorization.ToString(), body));

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>One call the adapter made to the stub GitHub.</summary>
public sealed record StubGitHubRequest(string Method, string PathAndQuery, string Authorization, string? Body);
