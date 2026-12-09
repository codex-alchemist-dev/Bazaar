using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.CredentialBroker.Wag.FakeAs;

/// <summary>
/// In-process fake OAuth authorization server for the Workload Authorization Grant (draft-carleton-workload-authz-grant-02).
/// It listens on 127.0.0.1 on an ephemeral port only, issues opaque access tokens, never issues refresh tokens, and
/// records (issuer, subject) pairs for tests. Test support only; no production project references it.
/// </summary>
public sealed class FakeWagAuthorizationServer : IAsyncDisposable
{
    private const int _tokenSlackSeconds = 5;
    private const string _tokenEndpointPath = "/token";
    private const string _metadataPath = "/.well-known/oauth-authorization-server";

    private readonly FakeWagAsOptions _options;
    private readonly WebApplication _app;
    private readonly Lock _gate = new();
    private readonly HashSet<(string Issuer, string Subject)> _seen = [];
    private readonly HashSet<(string Issuer, string Jti)> _usedJti = [];
    private readonly List<FakeWagIssuedToken> _issued = [];
    private Uri? _baseAddress;
    private bool _stopped;

    private FakeWagAuthorizationServer(FakeWagAsOptions options, WebApplication app)
    {
        _options = options;
        _app = app;
        // Cast to Delegate: the handler returns Task<IResult>, which the route handler must write, not discard.
        app.MapPost(_tokenEndpointPath, (Delegate)HandleTokenAsync);
        app.MapGet(_metadataPath, (Delegate)HandleMetadata);
    }

    /// <summary>The AS issuer identifier from the options.</summary>
    public string Issuer => _options.Issuer;

    /// <summary>The loopback base address the server listens on, for example http://127.0.0.1:54321.</summary>
    public Uri BaseAddress => _baseAddress ?? throw new InvalidOperationException("The fake authorization server has not started.");

    /// <summary>The token endpoint: the base address plus /token. Also accepted as an assertion audience.</summary>
    public Uri TokenEndpoint => new(BaseAddress, _tokenEndpointPath);

    /// <summary>Number of access tokens issued so far.</summary>
    public int TokensIssued
    {
        get
        {
            lock (_gate)
            {
                return _issued.Count;
            }
        }
    }

    /// <summary>Every (issuer, subject) pair whose assertion passed verification. The subject alone is never a key.</summary>
    public IReadOnlyCollection<(string Issuer, string Subject)> SeenAgents
    {
        get
        {
            lock (_gate)
            {
                return _seen.ToArray();
            }
        }
    }

    /// <summary>Every access token issued, with its audience and granted scope.</summary>
    public IReadOnlyList<FakeWagIssuedToken> IssuedTokens
    {
        get
        {
            lock (_gate)
            {
                return _issued.ToArray();
            }
        }
    }

    /// <summary>Starts the server on 127.0.0.1 with an OS-chosen port.</summary>
    public static async Task<FakeWagAuthorizationServer> StartAsync(
        FakeWagAsOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        // Endpoints set in code replace the URL settings, so ASPNETCORE_URLS cannot widen the bind.
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        WebApplication app = builder.Build();

        var server = new FakeWagAuthorizationServer(options, app);
        await app.StartAsync(cancellationToken);

        string address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.Single();
        server._baseAddress = new Uri(address);
        return server;
    }

    /// <summary>Stops the listener. Safe to call more than once.</summary>
    public async Task StopAsync()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private async Task<IResult> HandleTokenAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        IFormCollection form = await context.Request.ReadFormAsync(context.RequestAborted);
        long now = _options.TimeProvider.GetUtcNow().ToUnixTimeSeconds();

        if (Field(form, "grant_type") != WagProtocol.JwtBearerGrantType)
        {
            return TokenError("unsupported_grant_type", $"grant_type must be {WagProtocol.JwtBearerGrantType}.");
        }

        string? assertionText = Field(form, "assertion");
        if (string.IsNullOrEmpty(assertionText))
        {
            return TokenError("invalid_request", "assertion is missing. Action for the client: send the WAG as the assertion parameter.");
        }

        WagAssertion assertion;
        try
        {
            assertion = WagAssertionVerifier.Verify(
                assertionText,
                _options,
                now,
                [_options.Issuer, TokenEndpoint.AbsoluteUri]);
        }
        catch (WagRejectedException rejected)
        {
            return TokenError(rejected.Error, rejected.Message);
        }

        // A verified assertion counts as seen, and its jti is used up, even if a later check refuses the request.
        bool replayed;
        lock (_gate)
        {
            replayed = !_usedJti.Add((assertion.Issuer, assertion.Jti)) && _options.RejectReplayedJti;
            if (!replayed)
            {
                _seen.Add((assertion.Issuer, assertion.Subject));
            }
        }

        if (replayed)
        {
            return TokenError("invalid_grant", "The assertion jti was already used. Action for the platform that issued it: never reuse a jti; mint a fresh assertion for each request.");
        }

        string? resource = Field(form, "resource");
        if (!Uri.TryCreate(resource, UriKind.Absolute, out Uri? resourceUri) || resourceUri.Fragment.Length > 0)
        {
            return TokenError("invalid_target", "resource must be an absolute URI without a fragment (RFC 8707). Action for the client: send the resource the token is for.");
        }

        if (_options.AcceptedResources.Count > 0 && !_options.AcceptedResources.Contains(resource!, StringComparer.Ordinal))
        {
            return TokenError("invalid_target", "This authorization server does not serve that resource. Action for the client: request a resource this server serves, or ask the authorization server administrator to register it.");
        }

        // The request's scope parameter wins; otherwise the scope claim of the assertion is the request.
        string? requestedText = Field(form, "scope") ?? assertion.Scope;
        string[] requested = requestedText?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (requested.Any(token => !IsScopeToken(token)))
        {
            return TokenError("invalid_scope", "scope contains characters outside the RFC 6749 scope-token set. Action for the client: send space-separated scope tokens.");
        }

        string[] granted = requested
            .Where(token => _options.AllowedScopes.Contains(token))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (requested.Length > 0 && granted.Length == 0)
        {
            return TokenError("invalid_scope", "None of the requested scopes is allowed by this authorization server's policy. Action for the client: request only scopes in the policy, or ask the authorization server administrator to allow them.");
        }

        string? grantedScope = granted.Length == 0 ? null : string.Join(' ', granted);

        // Never outlive the assertion by more than a few seconds, and never beyond the configured token lifetime.
        long lifetime = Math.Min(
            (long)_options.TokenLifetime.TotalSeconds,
            assertion.ExpiresAt + _tokenSlackSeconds - now);
        int expiresIn = (int)Math.Max(1, lifetime);

        var token = new FakeWagIssuedToken(
            AccessToken: Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)),
            Audience: resource!,
            Issuer: assertion.Issuer,
            Subject: assertion.Subject,
            Scope: grantedScope,
            ExpiresAtUnix: now + expiresIn);
        lock (_gate)
        {
            _issued.Add(token);
        }

        var body = new Dictionary<string, object>
        {
            ["access_token"] = token.AccessToken,
            ["token_type"] = "Bearer",
            ["expires_in"] = expiresIn,
        };
        if (grantedScope is not null)
        {
            body["scope"] = grantedScope;
        }

        return Results.Json(body);
    }

    private IResult HandleMetadata()
    {
        var metadata = new Dictionary<string, object>
        {
            ["issuer"] = _options.Issuer,
            ["token_endpoint"] = TokenEndpoint.AbsoluteUri,
            ["grant_types_supported"] = new[] { WagProtocol.JwtBearerGrantType },
            ["authorization_grant_profiles_supported"] = new[] { WagProtocol.WagProfile },
        };
        return Results.Json(metadata);
    }

    private IResult TokenError(string error, string description)
    {
        var body = new Dictionary<string, string>
        {
            ["error"] = error,
            ["error_description"] = description,
        };
        if (!string.IsNullOrEmpty(_options.ErrorUriBase))
        {
            body["error_uri"] = $"{_options.ErrorUriBase}#{error}";
        }

        return Results.Json(body, statusCode: StatusCodes.Status400BadRequest);
    }

    private static string? Field(IFormCollection form, string name) =>
        form.TryGetValue(name, out var value) ? (string?)value : null;

    // RFC 6749 scope-token: %x21 / %x23-5B / %x5D-7E
    private static bool IsScopeToken(string token) =>
        token.All(c => c is >= '\x21' and <= '\x7E' and not '"' and not '\\');
}
