namespace Bazaar.Server.Identity.Kek.Tests;

/// <summary>
/// A DEK wrapped by the pre-split code (main before PR-A) must still unwrap through the moved providers. The fixture was generated on
/// main with the file provider: the key file, the wrapped blob and the key id. The DEK is 32 bytes of (i * 7), bound to AAD "dek-row-1".
/// </summary>
public sealed class OldBlobCompatibilityTests
{
    private static readonly string _fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "old-blobs", "file");

    [Fact]
    public async Task File_provider_opens_a_pre_split_wrap()
    {
        var root = Path.Combine(Path.GetTempPath(), "old-blob-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "keys"));
            File.Copy(Path.Combine(_fixtures, "keys", "kek.bin"), Path.Combine(root, "keys", "kek.bin"));
            var kek = KekProviderFactory.Create("file", root, KekOpenMode.OpenExisting, KekTestRegistrations.Default);
            using (kek as IDisposable)
            {
                Assert.Equal(await File.ReadAllTextAsync(Path.Combine(_fixtures, "kekid.txt"), TestContext.Current.CancellationToken), kek.KekId);
                var wrapped = await File.ReadAllBytesAsync(Path.Combine(_fixtures, "wrapped.bin"), TestContext.Current.CancellationToken);
                var dek = await kek.UnwrapAsync(kek.KekId, wrapped, "dek-row-1"u8.ToArray(), TestContext.Current.CancellationToken);
                Assert.Equal(Enumerable.Range(1, 32).Select(i => (byte)(i * 7)), dek);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
