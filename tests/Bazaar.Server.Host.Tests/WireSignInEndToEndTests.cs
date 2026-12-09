using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Http.RateLimiting;
using Bazaar.Server.Components.Remote;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.SignIn;
using Bazaar.Server.SignIn.Tokens;
using Bazaar.Server.SignIn.WebAuthn;
using Bazaar.Server.SignIn.WebAuthn.Registration;
using Bazaar.Server.Transport.WebSocket;
using Bazaar.Server.Wire.Connection;
using Cdax.Identity;
using Cdax.Identity.Passkeys;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// Doc 32 sections 4 and 5, doc 02 "Connection and handshake": the host's real composition (in-memory stores) registers a passkey with a
/// software authenticator, signs in, hands off, opens the wire socket and gets Welcome, and a guarded HTTP route honours the same token.
/// </summary>
public sealed class WireSignInEndToEndTests
{
    private static readonly Guid _owner = Guid.Parse("aaaaaaaa-0000-0000-0000-0000000000a1");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Audit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            lock (Entries) Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private sealed class Sink : IBootstrapCodeSink
    {
        public string? Code { get; private set; }

        public void Announce(string code, Guid principalId) => Code = code;
    }

    private sealed class DevEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "Bazaar.Server.Host.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    /// <summary>A software WebAuthn authenticator: ES256, attestation none.</summary>
    private sealed class Passkey
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(32);

        public string Attest(string challenge, string origin, string rpId)
        {
            var p = _key.ExportParameters(false);
            var authData = new List<byte>();
            authData.AddRange(SHA256.HashData(Encoding.UTF8.GetBytes(rpId)));
            authData.Add(0x01 | 0x04 | 0x40);
            authData.AddRange(new byte[4]);
            authData.AddRange(new byte[16]);
            authData.AddRange([(byte)(CredentialId.Length >> 8), (byte)CredentialId.Length]);
            authData.AddRange(CredentialId);
            authData.AddRange([0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 0x20]);
            authData.AddRange(p.Q.X!);
            authData.AddRange([0x22, 0x58, 0x20]);
            authData.AddRange(p.Q.Y!);

            var att = new List<byte> { 0xA3 };
            att.AddRange(Text("fmt"));
            att.AddRange(Text("none"));
            att.AddRange(Text("attStmt"));
            att.Add(0xA0);
            att.AddRange(Text("authData"));
            att.AddRange(Head(2, [.. authData]));
            return Serialize(ClientData("webauthn.create", challenge, origin), [.. att], null, null);
        }

        public string Assert(string challenge, string origin, string rpId, uint counter)
        {
            var authData = new byte[37];
            SHA256.HashData(Encoding.UTF8.GetBytes(rpId), authData);
            authData[32] = 0x01 | 0x04;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(authData.AsSpan(33), counter);
            var clientData = ClientData("webauthn.get", challenge, origin);
            var signed = new byte[authData.Length + 32];
            authData.CopyTo(signed, 0);
            SHA256.HashData(clientData, signed.AsSpan(authData.Length));
            var signature = _key.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            return Serialize(clientData, null, authData, signature);
        }

        private string Serialize(byte[] clientData, byte[]? attestation, byte[]? authData, byte[]? signature) =>
            JsonSerializer.Serialize(new
            {
                id = Base64Url(CredentialId),
                rawId = Base64Url(CredentialId),
                type = "public-key",
                response = attestation is not null
                    ? (object)new { clientDataJSON = Base64Url(clientData), attestationObject = Base64Url(attestation) }
                    : new { clientDataJSON = Base64Url(clientData), authenticatorData = Base64Url(authData!), signature = Base64Url(signature!) },
            });

        private static byte[] ClientData(string type, string challenge, string origin) =>
            JsonSerializer.SerializeToUtf8Bytes(new { type, challenge, origin, crossOrigin = false });

        private static string Base64Url(ReadOnlySpan<byte> bytes) => System.Buffers.Text.Base64Url.EncodeToString(bytes);

        private static byte[] Text(string s) => Head(3, Encoding.UTF8.GetBytes(s));

        private static byte[] Head(int major, byte[] payload)
        {
            var len = payload.Length;
            List<byte> head = len < 24 ? [(byte)((major << 5) | len)]
                : len < 256 ? [(byte)((major << 5) | 24), (byte)len]
                : [(byte)((major << 5) | 25), (byte)(len >> 8), (byte)len];
            head.AddRange(payload);
            return [.. head];
        }
    }

    private sealed class Server : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Http { get; init; }
        public required string Origin { get; init; }
        public required Uri WsUri { get; init; }
        public required Sink Sink { get; init; }
        public required Audit Audit { get; init; }
        public required InMemoryRefreshCredentialStore Store { get; init; }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.StopAsync(Ct);
            await App.DisposeAsync();
        }
    }

    private static async Task<Server> StartAsync()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var origin = $"http://localhost:{port}";

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["signin:enabled"] = "true",
            ["signin:rpId"] = "localhost",
            ["signin:webauthn:origins"] = origin,
            ["signin:webauthn:bootstrapPrincipalId"] = _owner.ToString(),
        }).Build();

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(origin);
        // The Postgres admin directories are registered but unused here (no database); resolve lazily.
        builder.Host.UseDefaultServiceProvider(o => { o.ValidateOnBuild = false; o.ValidateScopes = false; });
        var audit = new Audit();
        var sink = new Sink();
        var store = new InMemoryRefreshCredentialStore();
        store.SetHuman(new HumanRecord(_owner, "E2E Owner", "owner", "active"));

        var services = builder.Services;
        services.AddSingleton<IHostEnvironment>(new DevEnvironment());
        services.AddSingleton<IKekProvider>(new TestKek());
        services.AddSingleton<IAuditLog>(audit);
        services.AddSingleton<IBootstrapCodeSink>(sink);
        services.AddSingleton<IRefreshCredentialStore>(store);
        services.AddSingleton<IPasskeyCredentialStore, Cdax.Identity.InMemoryPasskeyCredentialStore>();
        // No database here, and a handoff code is never kept in process by the product (owner, 2026-12-06): the test supplies its own store.
        services.AddSingleton<Cdax.Identity.IHandoffCodeStore, Cdax.Identity.InMemoryHandoffCodeStore>();
        services.AddBazaarHttpRateLimiting(config);
        services.AddSingleton<Bazaar.Server.Http.Auth.IHttpCallerAuthenticator, Bazaar.Server.Http.Auth.HttpCallerAuthenticator>();
        new SignInComponent().AddServices(services, config);
        new SignInWebAuthnComponent().AddServices(services, config);
        services.AddBazaarRemoteAuth(config);
        services.AddBazaarHostWire(config);
        services.AddBazaarWebSocketTransport(config);

        var app = builder.Build();
        app.MapBazaarSignIn();
        app.MapBazaarSignInWebAuthn();
        app.MapBazaarAuthSignOut();
        app.MapGet("/guarded", (Func<HttpContext, Task<IResult>>)(http =>
            HttpCallerGuard.Guarded(http, (_, principal) => Task.FromResult(Results.Json(new { id = principal.Id, kind = principal.Kind })))));
        app.UseBazaarWebSocketTransport();
        await app.StartAsync(Ct);

        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(origin) };
        return new Server
        {
            App = app,
            Http = http,
            Origin = origin,
            WsUri = new Uri($"ws://localhost:{port}/ws"),
            Sink = sink,
            Audit = audit,
            Store = store,
        };
    }

    private static HttpRequestMessage Post(Server s, string path, object body, string? bearer = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Origin", s.Origin);
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return request;
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage reply) =>
        JsonElement.Parse(await reply.Content.ReadAsStringAsync(Ct));

    private sealed record Tokens(string Access, string Refresh);

    private static async Task<Tokens> SignInAsync(Server s, Passkey passkey)
    {
        // 1. Operator bootstrap: the one-time code registers the first passkey.
        var begin = await s.Http.SendAsync(Post(s, "/signin/register/begin", new { bootstrapCode = s.Sink.Code, label = "test key" }), Ct);
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        var beginJson = await JsonOf(begin);
        var finish = await s.Http.SendAsync(Post(s, "/signin/register", new
        {
            challengeId = beginJson.GetProperty("id").GetString(),
            attestation = passkey.Attest(beginJson.GetProperty("challenge").GetString()!, s.Origin, "localhost"),
        }), Ct);
        Assert.Equal(HttpStatusCode.OK, finish.StatusCode);

        // 2. Sign in with that passkey.
        var challenge = await JsonOf(await s.Http.SendAsync(Post(s, "/signin/challenge", new { }), Ct));
        var assert = await s.Http.SendAsync(Post(s, "/signin/assert?audience=native", new
        {
            challengeId = challenge.GetProperty("id").GetString(),
            assertion = passkey.Assert(challenge.GetProperty("challenge").GetString()!, s.Origin, "localhost", 1),
            audience = "native",
        }), Ct);
        Assert.Equal(HttpStatusCode.OK, assert.StatusCode);
        var redirect = (await JsonOf(assert)).GetProperty("redirect").GetString()!;
        var code = Uri.UnescapeDataString(redirect[(redirect.IndexOf("code=", StringComparison.Ordinal) + 5)..]);

        // 3. Redeem the handoff code for the session.
        var handoff = await s.Http.SendAsync(Post(s, "/auth/handoff", new { code, device_class = "linux", client_build = "test" }), Ct);
        Assert.Equal(HttpStatusCode.OK, handoff.StatusCode);
        var tokens = await JsonOf(handoff);
        return new Tokens(tokens.GetProperty("access_token").GetString()!, tokens.GetProperty("refresh_token").GetString()!);
    }

    private sealed class Socket : IAsyncDisposable
    {
        private readonly ClientWebSocket _ws = new();
        private readonly JsonWireCodec _codec = new();

        public int? CloseCode => _ws.CloseStatus is { } c ? (int)c : null;

        public async Task<Envelope?> HelloAsync(Uri uri, string? bearer, string? helloCredential = null)
        {
            if (bearer is not null) _ws.Options.SetRequestHeader("Authorization", "Bearer " + bearer);
            await _ws.ConnectAsync(uri, Ct);
            var hello = new Hello(1, 1, 0, ["json"], "device-e2e", "linux", "test", helloCredential, null);
            var envelope = new Envelope(1, WireTypes.Hello, EnvelopeKind.Request, "h1", null, null, null, null, _codec.EncodePayload(hello));
            var writer = new ArrayBufferWriter<byte>();
            _codec.Encode(envelope, writer);
            await _ws.SendAsync(writer.WrittenMemory, WebSocketMessageType.Text, true, Ct);
            return await ReceiveAsync();
        }

        public Welcome DecodeWelcome(Envelope? e) => _codec.DecodePayload<Welcome>(e!.Value);

        public async Task<Envelope?> ReceiveAsync()
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            var writer = new ArrayBufferWriter<byte>();
            while (true)
            {
                var result = await _ws.ReceiveAsync(writer.GetMemory(4096), cts.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    try { await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "ack", cts.Token); } catch (WebSocketException) { }
                    return null;
                }

                writer.Advance(result.Count);
                if (result.EndOfMessage) return _codec.Decode(writer.WrittenSpan);
            }
        }

        public async Task<int> WaitForCloseAsync()
        {
            while (await ReceiveAsync() is not null) { }
            return CloseCode ?? throw new InvalidOperationException("closed without a status");
        }

        public ValueTask DisposeAsync()
        {
            _ws.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private static async Task<HttpStatusCode> GuardedAsync(Server s, string? bearer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/guarded");
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return (await s.Http.SendAsync(request, Ct)).StatusCode;
    }

    [Fact]
    public async Task A_registered_passkey_signs_in_and_the_session_opens_the_wire_socket_and_a_guarded_route()
    {
        await using var server = await StartAsync();
        var tokens = await SignInAsync(server, new Passkey());

        // The socket: header credential, then Welcome naming the person.
        await using var socket = new Socket();
        var reply = await socket.HelloAsync(server.WsUri, tokens.Access);
        Assert.NotNull(reply);
        Assert.Equal(WireTypes.Welcome, reply.Value.T);
        Assert.Equal(_owner, socket.DecodeWelcome(reply).PrincipalId);

        // The same token on a guarded HTTP route: 200 with it, 401 without it or with a forged one.
        Assert.Equal(HttpStatusCode.OK, await GuardedAsync(server, tokens.Access));
        Assert.Equal(HttpStatusCode.Unauthorized, await GuardedAsync(server, null));
        Assert.Equal(HttpStatusCode.Unauthorized, await GuardedAsync(server, "v1.00000000000000000000000000000000.e30.AAAA"));

        // A credential sent in hello (no header) works the same.
        await using var viaHello = new Socket();
        var helloReply = await viaHello.HelloAsync(server.WsUri, null, tokens.Access);
        Assert.Equal(WireTypes.Welcome, helloReply!.Value.T);
    }

    [Fact]
    public async Task A_socket_without_a_valid_credential_is_closed_4401()
    {
        await using var server = await StartAsync();

        await using var none = new Socket();
        Assert.Null(await none.HelloAsync(server.WsUri, null));
        Assert.Equal(WireCloseCodes.AuthFailed, none.CloseCode);

        await using var forged = new Socket();
        Assert.Null(await forged.HelloAsync(server.WsUri, "v1.00000000000000000000000000000000.e30.AAAA"));
        Assert.Equal(WireCloseCodes.AuthFailed, forged.CloseCode);
    }

    [Fact]
    public async Task Refresh_issues_a_new_token_that_works_and_the_retired_secret_revokes_the_device_and_closes_the_socket()
    {
        await using var server = await StartAsync();
        var tokens = await SignInAsync(server, new Passkey());

        var refreshed = await server.Http.SendAsync(Post(server, "/auth/refresh", new { refresh_token = tokens.Refresh, device_class = "linux" }), Ct);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var next = await JsonOf(refreshed);
        var newAccess = next.GetProperty("access_token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, await GuardedAsync(server, newAccess));

        await using var socket = new Socket();
        Assert.Equal(WireTypes.Welcome, (await socket.HelloAsync(server.WsUri, newAccess))!.Value.T);

        // Presenting the retired refresh secret is reuse: the device is revoked, the live socket closes 4403, the token stops working.
        var reuse = await server.Http.SendAsync(Post(server, "/auth/refresh", new { refresh_token = tokens.Refresh, device_class = "linux" }), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        Assert.Equal(WireCloseCodes.Revoked, await socket.WaitForCloseAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, await GuardedAsync(server, newAccess));
    }

    [Fact]
    public async Task Signing_out_revokes_the_device_so_the_socket_closes_4403_and_the_token_is_refused()
    {
        await using var server = await StartAsync();
        var tokens = await SignInAsync(server, new Passkey());

        await using var socket = new Socket();
        Assert.Equal(WireTypes.Welcome, (await socket.HelloAsync(server.WsUri, tokens.Access))!.Value.T);

        using var signOut = new HttpRequestMessage(HttpMethod.Post, "/auth/signout");
        signOut.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Access);
        Assert.Equal(HttpStatusCode.NoContent, (await server.Http.SendAsync(signOut, Ct)).StatusCode);

        Assert.Equal(WireCloseCodes.Revoked, await socket.WaitForCloseAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, await GuardedAsync(server, tokens.Access));
        await using var again = new Socket();
        Assert.Null(await again.HelloAsync(server.WsUri, tokens.Access));
        Assert.Equal(WireCloseCodes.AuthFailed, again.CloseCode);
    }

    [Fact]
    public async Task A_signed_in_person_can_add_another_passkey_and_nobody_else_can()
    {
        await using var server = await StartAsync();
        var tokens = await SignInAsync(server, new Passkey());

        // Without a session and without the bootstrap code (now spent): refused.
        var anonymous = await server.Http.SendAsync(Post(server, "/signin/register/begin", new { label = "second" }), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        // With the session token: the ceremony starts and a second passkey registers.
        var begin = await server.Http.SendAsync(Post(server, "/signin/register/begin", new { label = "second" }, tokens.Access), Ct);
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        var beginJson = await JsonOf(begin);
        var second = new Passkey();
        var finish = await server.Http.SendAsync(Post(server, "/signin/register", new
        {
            challengeId = beginJson.GetProperty("id").GetString(),
            attestation = second.Attest(beginJson.GetProperty("challenge").GetString()!, server.Origin, "localhost"),
        }, tokens.Access), Ct);
        Assert.Equal(HttpStatusCode.OK, finish.StatusCode);

        // A forged token resolves nobody.
        var forged = await server.Http.SendAsync(Post(server, "/signin/register/begin", new { label = "x" }, "v1.00000000000000000000000000000000.e30.AAAA"), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, forged.StatusCode);
    }
}
