using System.Security.Cryptography;

namespace Module.Portability;

/// <summary>Streams a file and returns its byte count and SHA-256, the same pair the bundle manifest records.</summary>
public static class ExportedFileHasher
{
    public static async Task<ExportedFile> HashAsync(string path, Stream stream, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            total += read;
        }

        return new ExportedFile(path, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), total);
    }
}
