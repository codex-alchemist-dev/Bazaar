using System.Text.Json;
using Bazaar.Server.DataVolume;
using Cdax.Setup;

namespace Bazaar.Server.Setup.Storage;

/// <summary>
/// The host config file the volume bootstrap writes on the boot root (doc 63 section 10): <c>config/volume.json</c> with the
/// data root, the install id, the volume id, the instance class, when the plan names one the identity KEK provider kind, and, for a production instance, the sealed Vault section (doc 61). The host reads it as configuration below environment
/// variables. It holds no key and no secret.
/// </summary>
public static class VolumeHostConfigFile
{
    /// <summary>The status and sign-in listener port the host binds by default (<c>BazaarStatusOptions.Port</c>); the loopback sign-in origin uses it.</summary>
    public const int LoopbackPort = 7390;

    /// <summary>Path of the file relative to the boot root.</summary>
    public const string RelativePath = "config/volume.json";

    /// <summary>The file for <paramref name="bootRoot"/>.</summary>
    public static string PathFor(string bootRoot) => Path.Combine(bootRoot, "config", "volume.json");

    /// <summary>Writes the file through a temporary file and a rename, so a crash never leaves half a file.</summary>
    public static async Task WriteAsync(string bootRoot, string dataRoot, DataVolumeDescriptor descriptor, string? kekProvider, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bootRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentNullException.ThrowIfNull(descriptor);

        var path = PathFor(bootRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var buffer = new MemoryStream();
        await using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("Bazaar");
            writer.WriteStartObject("Host");
            writer.WriteString("DataRoot", dataRoot);
            writer.WriteString("InstallId", descriptor.InstallId);
            writer.WriteString("VolumeId", descriptor.VolumeId);
            writer.WriteString("InstanceClass", descriptor.InstanceClass.ToString());
            writer.WriteEndObject();
            if (!string.IsNullOrWhiteSpace(kekProvider))
            {
                writer.WriteStartObject("Identity");
                writer.WriteString("KekProvider", kekProvider);
                writer.WriteEndObject();
            }

            // Doc 61 and DECISIONS-LOG round 30: on a production install the Vault (Soul charters, agent memory) is sealed, and its plaintext
            // mount lives on the encrypted volume this setup created, so setup may attest that. A development instance is left alone.
            if (descriptor.InstanceClass == InstanceClass.Production)
            {
                var mountRoot = Path.Combine(dataRoot, "vault-mount");
                writer.WriteStartObject("SealedVault");
                writer.WriteBoolean("Enabled", true);
                writer.WriteString("Name", "company");
                writer.WriteString("MountRoot", mountRoot);
                writer.WriteBoolean("MountRootAttested", true);
                writer.WriteEndObject();

                // Sealed git makes its short-lived plaintext working copies only under TempRoot and fails closed when it is unset
                // (doc 61 invariant 1), so the sealed Vault could not run on a production install without it. It sits inside the mount root.
                writer.WriteStartObject("SealedGit");
                writer.WriteString("TempRoot", Path.Combine(mountRoot, "tmp"));
                writer.WriteEndObject();
            }

            writer.WriteEndObject();

            // Sign-in is closed by default (doc 32 section 4): no relying-party id means no passkey can be enrolled or used. Setup gives a
            // production install the one setting set that needs no operator domain: the loopback origin, so the owner can sign in on the
            // server machine. A remote origin is the operator's to add (the plan keys for it are a separate proposal); the bootstrap
            // principal is the owner row setup creates later, so it is not written here.
            if (descriptor.InstanceClass == InstanceClass.Production)
            {
                writer.WriteStartObject("signin");
                writer.WriteBoolean("enabled", true);
                writer.WriteString("rpId", "localhost");
                writer.WriteStartObject("webauthn");
                writer.WriteString("origins", "http://localhost:" + LoopbackPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        var temporary = path + ".tmp";
        await File.WriteAllBytesAsync(temporary, buffer.ToArray(), cancellationToken);
        File.Move(temporary, path, overwrite: true);
    }
}
