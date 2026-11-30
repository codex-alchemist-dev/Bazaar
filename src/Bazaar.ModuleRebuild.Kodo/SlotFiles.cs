using System.Security.Cryptography;
using Cdax.Kodo.Sentinel;

namespace Bazaar.ModuleRebuild.Kodo;

/// <summary>Writes a slot's files under the runtime root (<c>&lt;root&gt;/&lt;slot-id&gt;/...</c>), the layout doc 46 section 6.2 gives. Paths that leave the slot are refused.</summary>
public sealed class DirectorySlotWriter(string runtimeRoot) : ISlotWriter
{
    /// <inheritdoc />
    public void ClearSlot(string slotId)
    {
        var dir = SlotDirectory(slotId);
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }

        Directory.CreateDirectory(dir);
    }

    /// <inheritdoc />
    public void WriteSlotFile(string slotId, string relativePath, ReadOnlyMemory<byte> bytes)
    {
        var root = Path.GetFullPath(SlotDirectory(slotId)) + Path.DirectorySeparatorChar;
        var target = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!target.StartsWith(root, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"'{relativePath}' leaves the slot.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target, bytes.ToArray());
    }

    private string SlotDirectory(string slotId) =>
        slotId is "slot-a" or "slot-b" ? Path.Combine(runtimeRoot, slotId) : throw new ArgumentException("Unknown slot.", nameof(slotId));
}

/// <summary>
/// A development-only signer over an RSA private key in a PEM file (<c>ModuleRebuild:Signer=dev</c>). The matching public key must be in the
/// sentinel's trust root under <paramref name="keyId"/>. Production custody is the owner's choice and is not this class.
/// </summary>
public sealed class DevRuntimeSigner : IRuntimeSigner, IDisposable
{
    private readonly RSA _key = RSA.Create();

    /// <summary>Loads the key from <paramref name="pemPath"/>.</summary>
    public DevRuntimeSigner(string keyId, string pemPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        KeyId = keyId;
        _key.ImportFromPem(File.ReadAllText(pemPath));
    }

    /// <inheritdoc />
    public string KeyId { get; }

    /// <inheritdoc />
    public string Sign(ReadOnlySpan<byte> message) =>
        Convert.ToBase64String(_key.SignData(message, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

    /// <inheritdoc />
    public void Dispose() => _key.Dispose();
}

/// <summary>
/// Read-only view of the runtime root for the host: only the active pointer is read, to find the inactive slot. The host never writes a root
/// file; the sentinel is the only writer of the pointer files (doc 46 section 6.3).
/// </summary>
public sealed class RuntimeRootReader(string runtimeRoot) : ISentinelFileStore
{
    /// <inheritdoc />
    public byte[]? ReadRootFile(string name)
    {
        var path = Path.Combine(runtimeRoot, name);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, ReadOnlyMemory<byte>> ReadSlot(string slotId) => new Dictionary<string, ReadOnlyMemory<byte>>();

    /// <inheritdoc />
    public void ReplaceRootFile(string name, ReadOnlyMemory<byte> bytes) => throw new NotSupportedException("The host never writes a root file.");

    /// <inheritdoc />
    public void DeleteRootFile(string name) => throw new NotSupportedException("The host never writes a root file.");
}
