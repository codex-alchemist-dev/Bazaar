using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bazaar.Server.Notifications.Fcm.Tests;

/// <summary>
/// A throwaway service-account file with an RSA key generated at runtime. No key is checked in. The file is deleted on dispose.
/// </summary>
internal sealed class TestServiceAccount : IDisposable
{
    public const string TokenUri = "https://oauth2.googleapis.com/token";
    public const string ClientEmail = "sender@example.test";

    public TestServiceAccount()
    {
        Rsa = RSA.Create(2048);
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        var json = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["type"] = "service_account",
            ["project_id"] = "test-project",
            ["client_email"] = ClientEmail,
            ["private_key"] = Rsa.ExportPkcs8PrivateKeyPem(),
            ["token_uri"] = TokenUri,
        });
        File.WriteAllText(Path, json, Encoding.UTF8);
        if (!OperatingSystem.IsWindows())
        {
            // The channel refuses a group- or world-readable key file, so the throwaway file is owner-only.
            File.SetUnixFileMode(Path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    /// <summary>The path of the service-account file.</summary>
    public string Path { get; }

    /// <summary>The key the file holds, so tests can verify signatures.</summary>
    public RSA Rsa { get; }

    /// <summary>Options that point at this file, for project <c>test-project</c>.</summary>
    public FcmOptions Options() => new("test-project", Path);

    /// <inheritdoc />
    public void Dispose()
    {
        Rsa.Dispose();
        if (File.Exists(Path))
        {
            File.Delete(Path);
        }
    }
}
