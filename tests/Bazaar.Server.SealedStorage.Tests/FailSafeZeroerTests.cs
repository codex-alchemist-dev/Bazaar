namespace Bazaar.Server.SealedStorage.Tests;

[Collection("zeroer-registry")]
public sealed class FailSafeZeroerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-failsafe-" + Guid.NewGuid().ToString("N"));

    public FailSafeZeroerTests()
    {
        Directory.CreateDirectory(_dir);
        SecureFileZeroerRegistry.Reset();
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task Without_a_provider_the_file_is_deleted_unzeroed_and_unverified()
    {
        var path = Path.Combine(_dir, "f");
        await File.WriteAllTextAsync(path, "x");

        Assert.Same(UnverifiedFileZeroer.Instance, SecureFileZeroerRegistry.Current);
        Assert.Equal(WipeOutcome.DeletedUnverified, SecureFileWipe.ZeroAndDelete(path, _dir));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task A_registered_zeroer_is_asked_for_the_zeroing_step()
    {
        var path = Path.Combine(_dir, "f");
        await File.WriteAllTextAsync(path, "x");
        SecureFileZeroerRegistry.Register(new Fixed(WipeOutcome.Zeroed));
        try
        {
            Assert.Equal(WipeOutcome.Zeroed, SecureFileWipe.ZeroAndDelete(path, _dir));
            Assert.False(File.Exists(path));
        }
        finally
        {
            SecureFileZeroerRegistry.Reset();
        }
    }

    private sealed class Fixed(WipeOutcome outcome) : ISecureFileZeroer
    {
        public WipeOutcome Zero(string path) => outcome;
    }
}
