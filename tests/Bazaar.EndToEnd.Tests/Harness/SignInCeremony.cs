using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bazaar.Client.SignIn;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// The passkey sign-in of doc 32 section 4 against a running host, driven the way the sign-in page's script drives it: register the first
/// passkey with the one-time bootstrap code, then challenge, assert, and take the handoff code from the redirect. The last step, trading
/// the code for tokens, is the client's own <see cref="HttpSignInService"/>, so the client code under test is the shipped one.
/// </summary>
public sealed class SignInCeremony(HttpClient http, string origin, string rpId, SoftwarePasskey? passkey = null)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public SoftwarePasskey Passkey { get; } = passkey ?? new();

    /// <summary>
    /// Enrols <see cref="Passkey"/>: with the one-time bootstrap code when there is no session yet, or with a signed-in person's access
    /// token (doc 32 section 4). Returns the HTTP status of each step.
    /// </summary>
    public async Task<(HttpStatusCode Begin, HttpStatusCode Finish)> RegisterAsync(string? bootstrapCode, string? bearer, CancellationToken ct)
    {
        using var begin = await http.SendAsync(Post("/signin/register/begin", new { bootstrapCode, label = "e2e passkey" }, bearer), ct);
        if (begin.StatusCode != HttpStatusCode.OK) return (begin.StatusCode, default);
        var body = await begin.Content.ReadFromJsonAsync<JsonElement>(_json, ct);
        using var finish = await http.SendAsync(Post("/signin/register", new
        {
            challengeId = body.GetProperty("id").GetString(),
            attestation = Passkey.Attest(body.GetProperty("challenge").GetString()!, origin, rpId),
        }, bearer), ct);
        return (begin.StatusCode, finish.StatusCode);
    }

    /// <summary>Signs in with <see cref="Passkey"/> for the native audience and returns the <c>bazaar://signin?code=...</c> redirect, or null when refused.</summary>
    public async Task<string?> AssertAsync(CancellationToken ct)
    {
        using var challengeReply = await http.SendAsync(Post("/signin/challenge", new { }), ct);
        if (challengeReply.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"challenge {(int)challengeReply.StatusCode}: {await challengeReply.Content.ReadAsStringAsync(ct)}");
        var challenge = await challengeReply.Content.ReadFromJsonAsync<JsonElement>(_json, ct);
        using var assert = await http.SendAsync(Post("/signin/assert?audience=native", new
        {
            challengeId = challenge.GetProperty("id").GetString(),
            assertion = Passkey.Assert(challenge.GetProperty("challenge").GetString()!, origin, rpId),
            audience = "native",
        }), ct);
        if (assert.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"assert {(int)assert.StatusCode}: {await assert.Content.ReadAsStringAsync(ct)}");
        return (await assert.Content.ReadFromJsonAsync<JsonElement>(_json, ct)).GetProperty("redirect").GetString();
    }

    private HttpRequestMessage Post(string path, object body, string? bearer = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: _json) };
        if (bearer is not null) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        request.Headers.TryAddWithoutValidation("Origin", origin);
        return request;
    }
}
