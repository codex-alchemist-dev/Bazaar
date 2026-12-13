using System.Buffers.Text;
using System.Text.Json;
using Android.App;
using Android.Content;
using Android.Credentials;
using Android.OS;
using Bazaar.Client.DeviceEnrolment;

namespace Bazaar.Client.Android.Approvals;

/// <summary>
/// Creates the platform credential of enrolment (doc 32 section 5b step 2, doc 48 section 8.1) with the system Credential Manager
/// (<c>android.credentials</c>, API 34 and later, so no extra package). It asks for a WebAuthn registration whose challenge is the
/// enrolment formula, an ES256 key, user verification required, a platform authenticator and attestation <c>none</c>, which the
/// server enrols as unattested (its factor claims never count). The relying party id is the server's host name; the operator lists the
/// app's origin among the sign-in origins (PROPOSED, doc 32 5b). Cancelling, no provider or any error gives null, so nothing is sent.
/// UNVERIFIED on device: this head cannot be built in CI.
/// </summary>
public sealed class AndroidPlatformCredentialCreator(Func<Activity?> activity, string relyingPartyId) : IPlatformCredentialCreator
{
    private const string PublicKeyType = "androidx.credentials.TYPE_PUBLIC_KEY_CREDENTIAL";
    private const string RequestKey = "androidx.credentials.BUNDLE_KEY_REQUEST_JSON";
    private const string ResponseKey = "androidx.credentials.BUNDLE_KEY_REGISTRATION_RESPONSE_JSON";

    /// <inheritdoc />
    public async ValueTask<PlatformCredential?> CreateAsync(byte[] challenge, Guid humanId, Guid deviceId, CancellationToken cancellationToken)
    {
        var current = activity();
        if (current is null || string.IsNullOrWhiteSpace(relyingPartyId)
            || (CredentialManager?)current.GetSystemService(Context.CredentialService) is not { } manager)
        {
            return null;
        }

        var data = new Bundle();
        data.PutString(RequestKey, RequestJson(challenge, humanId, relyingPartyId));
        var request = new CreateCredentialRequest.Builder(PublicKeyType, data, new Bundle()).Build();
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancel = new CancellationSignal();
        using var registration = cancellationToken.Register(() =>
        {
            cancel.Cancel();
            done.TrySetResult(null);
        });
        manager.CreateCredential(current, request, cancel, current.MainExecutor!, new Receiver(done));
        return ParseResponse(await done.Task.ConfigureAwait(false));
    }

    /// <summary>The WebAuthn creation options as JSON. Public for tests that run without a device.</summary>
    public static string RequestJson(byte[] challenge, Guid humanId, string rpId)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("challenge", Base64Url.EncodeToString(challenge));
            w.WriteStartObject("rp");
            w.WriteString("id", rpId);
            w.WriteString("name", "Bazaar");
            w.WriteEndObject();
            w.WriteStartObject("user");
            w.WriteString("id", Base64Url.EncodeToString(humanId.ToByteArray()));
            w.WriteString("name", "owner");
            w.WriteString("displayName", "Owner");
            w.WriteEndObject();
            w.WriteStartArray("pubKeyCredParams");
            w.WriteStartObject();
            w.WriteString("type", "public-key");
            w.WriteNumber("alg", -7);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteStartObject("authenticatorSelection");
            w.WriteString("authenticatorAttachment", "platform");
            w.WriteString("residentKey", "preferred");
            w.WriteString("userVerification", "required");
            w.WriteEndObject();
            w.WriteString("attestation", "none");
            w.WriteNumber("timeout", 60000);
            w.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Reads the raw id, attestation object and client data out of a registration response, or null when any is missing.</summary>
    public static PlatformCredential? ParseResponse(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var response = root.GetProperty("response");
            var rawId = Base64Url.DecodeFromChars(root.GetProperty("rawId").GetString());
            var attestation = Base64Url.DecodeFromChars(response.GetProperty("attestationObject").GetString());
            var clientData = Base64Url.DecodeFromChars(response.GetProperty("clientDataJSON").GetString());
            return rawId.Length == 0 || attestation.Length == 0 || clientData.Length == 0 ? null : new PlatformCredential(rawId, attestation, clientData);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    private sealed class Receiver(TaskCompletionSource<string?> done) : Java.Lang.Object, IOutcomeReceiver
    {
        public void OnResult(Java.Lang.Object? result) =>
            done.TrySetResult((result as CreateCredentialResponse)?.Data?.GetString(ResponseKey));

        public void OnError(Java.Lang.Throwable? error) => done.TrySetResult(null);
    }
}
