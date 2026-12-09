namespace Bazaar.Server.SealedBootstrap.Tests;

public sealed class WindowsFileIdentityReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-win-identity-" + Guid.NewGuid().ToString("N"));

    public WindowsFileIdentityReaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void A_path_can_be_identified_while_the_import_holds_the_file_with_no_sharing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Windows identity reader runs on Windows only.");
        var path = Path.Combine(_dir, "source.txt");
        File.WriteAllText(path, "value");
        var reader = new WindowsFileIdentityReader();

        using var handle = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var opened = reader.FromOpenFile(handle);
        var named = reader.FromPath(path);
        Assert.NotNull(opened);
        Assert.NotNull(named);
        Assert.True(named.Value.IsSameFile(opened.Value));
    }

    [Fact]
    public void A_missing_path_has_no_identity()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Windows identity reader runs on Windows only.");

        Assert.Null(new WindowsFileIdentityReader().FromPath(Path.Combine(_dir, "absent.txt")));
    }
}
