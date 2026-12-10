using System.Net;
using System.Net.Http.Headers;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.SignIn;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Gaps 3 and 4 of GAPS.md (doc 32 sections 4 and 5; doc 02 "Connection and handshake"): the real host with the dev token switched off.
/// A person registers a passkey with the one-time bootstrap code the host prints, signs in with it, and the client's own sign-in service
/// trades the handoff code for a token pair. That token, and nothing else, opens the wire socket, and a headless wire client chats with
/// an agent on it. Refresh, reuse of a retired refresh secret and sign-out are exercised against the same process. There is no pairing
/// step to test: the owner removed device pairing on 2026-11-16 (doc 32 section 3).
/// </summary>
public sealed class SignInTests(SignInEndToEndFixture env) : IClassFixture<SignInEndToEndFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient NewHttp()
    {
        // The page origin and the Host header must agree (the sign-in routes refuse an Origin that is not the request's own), so the
        // client reaches the host as "localhost", the name the relying-party id is bound to.
        return new HttpClient { BaseAddress = new Uri(env.Origin + "/"), Timeout = TimeSpan.FromSeconds(30) };
    }

    private static WireClient NewWire(SignInEndToEndFixture env, string? credential) => new(
        new WebSocketWireTransportFactory(env.Host.WireUri),
        new JsonWireCodec(),
        new InMemoryCursorStore(),
        new WireClientOptions { DeviceId = "e2e-device", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = credential },
        TimeProvider.System);

    /// <summary>A freshly signed-in device: the shipped client service, its session store, and the person's passkey.</summary>
    private sealed record Device(HttpClient Http, HttpSignInService SignIn, InMemorySessionStore Store, ClientSession Session, SignInCeremony Ceremony) : IDisposable
    {
        public void Dispose() => Http.Dispose();
    }

    private static readonly SemaphoreSlim _provisionerGate = new(1, 1);
    private static string? _provisionerToken;

    /// <summary>
    /// The access token of the first device, signed in with the one-time bootstrap code. It is never revoked by a test: other devices
    /// use it to add their own passkey, because in this design one passkey is one device (doc 32 section 4, "device id is what the
    /// handoff carries").
    /// </summary>
    private async Task<string> ProvisionerTokenAsync()
    {
        await _provisionerGate.WaitAsync(Ct);
        try
        {
            if (_provisionerToken is not null) return _provisionerToken;
            using var http = NewHttp();
            var code = env.BootstrapCode();
            Assert.False(string.IsNullOrEmpty(code), "The host printed no sign-in bootstrap code:\n" + env.Host.Log);
            var ceremony = new SignInCeremony(http, env.Origin, SignInEndToEndFixture.RpId);
            var (begin, finish) = await ceremony.RegisterAsync(code, null, Ct);
            Assert.Equal(HttpStatusCode.OK, begin);
            Assert.Equal(HttpStatusCode.OK, finish);
            var redirect = await ceremony.AssertAsync(Ct);
            var signIn = new HttpSignInService(http, new InMemorySessionStore(), "terminal", "0.0.0-e2e");
            var result = await signIn.RedeemHandoffAsync(redirect!, Ct);
            Assert.True(result.Succeeded, result.Message);
            return _provisionerToken = (await signIn.CurrentSessionAsync(Ct))!.AccessToken;
        }
        finally
        {
            _provisionerGate.Release();
        }
    }

    /// <summary>A passkey enrolled for a new device by the signed-in provisioner, and the ceremony that drives it.</summary>
    private async Task<SignInCeremony> NewDevicePasskeyAsync(HttpClient http)
    {
        var bearer = await ProvisionerTokenAsync();
        var ceremony = new SignInCeremony(http, env.Origin, SignInEndToEndFixture.RpId);
        var (begin, finish) = await ceremony.RegisterAsync(null, bearer, Ct);
        Assert.Equal(HttpStatusCode.OK, begin);
        Assert.Equal(HttpStatusCode.OK, finish);
        return ceremony;
    }

    /// <summary>Signs a new device in with its own passkey, through the shipped client sign-in service.</summary>
    private async Task<Device> SignInDeviceAsync(string deviceClass = "terminal")
    {
        var http = NewHttp();
        var ceremony = await NewDevicePasskeyAsync(http);
        var redirect = await ceremony.AssertAsync(Ct);
        Assert.NotNull(redirect);

        var store = new InMemorySessionStore();
        var signIn = new HttpSignInService(http, store, deviceClass, "0.0.0-e2e");
        var result = await signIn.RedeemHandoffAsync(redirect, Ct);
        Assert.True(result.Succeeded, result.Message);
        var session = await signIn.CurrentSessionAsync(Ct);
        return new Device(http, signIn, store, session!, ceremony);
    }

    [Fact]
    public async Task The_dev_token_is_refused_once_dev_auth_is_off()
    {
        env.RequireRunning();
        var client = NewWire(env, EndToEndFixture.DevToken);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        var run = client.RunAsync(cts.Token);
        await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(15), Ct));
        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }

        Assert.Equal(WireClientStopReason.AuthFailed, client.Stopped);
    }

    [Fact]
    public async Task Registration_without_the_bootstrap_code_is_refused_and_a_wrong_code_does_not_work()
    {
        env.RequireRunning();
        using var http = NewHttp();
        var ceremony = new SignInCeremony(http, env.Origin, SignInEndToEndFixture.RpId);

        var (begin, _) = await ceremony.RegisterAsync("not-the-bootstrap-code", null, Ct);

        Assert.NotEqual(HttpStatusCode.OK, begin);
    }

    [Fact]
    public async Task A_person_signs_in_with_a_passkey_and_the_server_names_them_and_their_device()
    {
        env.RequireRunning();
        using var device = await SignInDeviceAsync();

        var who = await new HttpWhoAmIClient(device.Http).WhoAmIAsync(device.Session, Ct);

        Assert.Equal(WhoAmIOutcome.Found, who.Outcome);
        Assert.Equal(EndToEndFixture.OwnerId, who.Person!.HumanId);
        Assert.Equal("owner", who.Person.Role);
        Assert.NotEqual(Guid.Empty, who.Person.DeviceId);
    }

    [Fact]
    public async Task A_handoff_code_works_once_and_a_forged_one_never()
    {
        env.RequireRunning();
        using var http = NewHttp();
        var ceremony = await NewDevicePasskeyAsync(http);
        var redirect = await ceremony.AssertAsync(Ct);
        Assert.NotNull(redirect);

        var first = new HttpSignInService(http, new InMemorySessionStore(), "terminal", "0.0.0-e2e");
        var second = new HttpSignInService(http, new InMemorySessionStore(), "terminal", "0.0.0-e2e");
        Assert.True((await first.RedeemHandoffAsync(redirect, Ct)).Succeeded);
        Assert.Equal(SignInOutcome.Refused, (await second.RedeemHandoffAsync(redirect, Ct)).Outcome);
        Assert.Equal(SignInOutcome.Refused, (await second.RedeemHandoffAsync("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", Ct)).Outcome);
    }

    [Fact]
    public async Task A_device_class_the_database_refuses_answers_400_not_a_stack_trace_and_keeps_the_code()
    {
        env.RequireRunning();
        using var http = NewHttp();
        var ceremony = await NewDevicePasskeyAsync(http);
        var redirect = await ceremony.AssertAsync(Ct);
        var code = HandoffCode.TryRead(redirect);
        Assert.NotNull(code);

        using var bad = await http.PostAsync("auth/handoff", System.Net.Http.Json.JsonContent.Create(new { code, device_class = "headless", client_build = "x" }), Ct);
        var body = await bad.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.DoesNotContain("Exception", body, StringComparison.Ordinal);

        // The code was not burned: the same code still redeems with a valid class.
        var result = await new HttpSignInService(http, new InMemorySessionStore(), "terminal", "0.0.0-e2e").RedeemHandoffAsync(redirect!, Ct);
        Assert.True(result.Succeeded, result.Message);
    }

    [Fact]
    public async Task A_signed_out_device_signs_back_in_with_the_same_passkey_as_the_same_device()
    {
        env.RequireRunning();
        using var device = await SignInDeviceAsync();
        var who = new HttpWhoAmIClient(device.Http);
        var first = (await who.WhoAmIAsync(device.Session, Ct)).Person!;

        using var signOut = new HttpRequestMessage(HttpMethod.Post, "auth/signout");
        signOut.Headers.Authorization = new AuthenticationHeaderValue("Bearer", device.Session.AccessToken);
        using var signedOut = await device.Http.SendAsync(signOut, Ct);
        Assert.Equal(HttpStatusCode.NoContent, signedOut.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await WhoAmIStatusAsync(device.Http, device.Session.AccessToken));

        // The same passkey signs in again (doc 32 section 5, "Resuming a device"): the same device, with a working new session.
        var again = await device.Ceremony.AssertAsync(Ct);
        var resumed = new HttpSignInService(device.Http, new InMemorySessionStore(), "terminal", "0.0.0-e2e");
        var result = await resumed.RedeemHandoffAsync(again!, Ct);
        Assert.True(result.Succeeded, result.Message);
        var session = (await resumed.CurrentSessionAsync(Ct))!;
        var second = (await who.WhoAmIAsync(session, Ct)).Person!;
        Assert.Equal(first.DeviceId, second.DeviceId);
        Assert.Equal(first.HumanId, second.HumanId);

        // The access token from before the sign-out stays dead after the resume (doc 32 section 5, "Token revision"); the new one works.
        Assert.Equal(HttpStatusCode.Unauthorized, await WhoAmIStatusAsync(device.Http, device.Session.AccessToken));
        Assert.Equal(HttpStatusCode.OK, await WhoAmIStatusAsync(device.Http, session.AccessToken));
        Assert.True((await resumed.RefreshAsync(Ct)).Succeeded);
    }

    [Fact]
    public async Task A_device_revoked_for_another_reason_than_sign_out_is_not_resumed_by_the_passkey()
    {
        env.RequireRunning();
        using var device = await SignInDeviceAsync();
        var deviceId = (await new HttpWhoAmIClient(device.Http).WhoAmIAsync(device.Session, Ct)).Person!.DeviceId;

        // An owner revocation records no sign-out reason (doc 32 section 5).
        await using (var revoke = env.Db.CreateCommand("UPDATE device SET revoked_at = now(), revision = revision + 1 WHERE id = $1"))
        {
            revoke.Parameters.AddWithValue(deviceId);
            Assert.Equal(1, await revoke.ExecuteNonQueryAsync(Ct));
        }

        var again = await device.Ceremony.AssertAsync(Ct);
        var result = await new HttpSignInService(device.Http, new InMemorySessionStore(), "terminal", "0.0.0-e2e").RedeemHandoffAsync(again!, Ct);
        Assert.Equal(SignInOutcome.Refused, result.Outcome);
    }

    [Fact]
    public async Task The_signed_in_headless_client_chats_with_an_agent_over_the_wire()
    {
        env.RequireRunning();
        using var device = await SignInDeviceAsync();
        var lane = EndToEndFixture.LaneOf("signin-chat");
        var client = NewWire(env, device.Session.AccessToken);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(90));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);

        const string question = "Say hello to the signed-in client.";
        var sent = await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(lane.GcId, question, [lane.AgentId], null), cts.Token);
        Assert.True(sent.N >= 1);

        WireGcMessage? reply = null;
        while (reply is null)
        {
            var message = await client.Messages.ReadAsync(cts.Token);
            if (message.AuthorId == lane.AgentId && message.Text.Contains(question, StringComparison.Ordinal)) reply = message;
        }

        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }

        Assert.Equal(lane.AgentId, reply.AuthorId);
    }

    [Fact]
    public async Task Refresh_gives_a_working_token_and_reusing_the_retired_secret_revokes_the_device()
    {
        env.RequireRunning();
        using var device = await SignInDeviceAsync();
        var retired = device.Session;

        var refreshed = await device.SignIn.RefreshAsync(Ct);
        Assert.True(refreshed.Succeeded, refreshed.Message);
        var current = (await device.SignIn.CurrentSessionAsync(Ct))!;
        Assert.Equal(HttpStatusCode.OK, await WhoAmIStatusAsync(device.Http, current.AccessToken));

        // The retired refresh secret is a replay: the server revokes the whole device (doc 32 section 5), so even the new token stops.
        await device.Store.SaveAsync(retired, Ct);
        var replay = await device.SignIn.RefreshAsync(Ct);
        Assert.Equal(SignInOutcome.Refused, replay.Outcome);
        Assert.Equal(HttpStatusCode.Unauthorized, await WhoAmIStatusAsync(device.Http, current.AccessToken));

        // A revocation by reuse detection is final: the passkey cannot bring the device back.
        var again = await device.Ceremony.AssertAsync(Ct);
        var result = await new HttpSignInService(device.Http, new InMemorySessionStore(), "terminal", "0.0.0-e2e").RedeemHandoffAsync(again!, Ct);
        Assert.Equal(SignInOutcome.Refused, result.Outcome);
    }

    [Fact]
    public async Task Signing_out_revokes_the_device_so_the_token_is_refused_on_http_and_on_the_socket()
    {
        env.RequireRunning();
        using var device = await SignInDeviceAsync();
        var token = device.Session.AccessToken;
        Assert.Equal(HttpStatusCode.OK, await WhoAmIStatusAsync(device.Http, token));

        using var signOut = new HttpRequestMessage(HttpMethod.Post, "auth/signout");
        signOut.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var reply = await device.Http.SendAsync(signOut, Ct);
        Assert.Equal(HttpStatusCode.NoContent, reply.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await WhoAmIStatusAsync(device.Http, token));
        var client = NewWire(env, token);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        var run = client.RunAsync(cts.Token);
        await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(15), Ct));
        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
        Assert.Equal(WireClientStopReason.AuthFailed, client.Stopped);
    }

    private static async Task<HttpStatusCode> WhoAmIStatusAsync(HttpClient http, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "auth/whoami");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var reply = await http.SendAsync(request, Ct);
        return reply.StatusCode;
    }
}
