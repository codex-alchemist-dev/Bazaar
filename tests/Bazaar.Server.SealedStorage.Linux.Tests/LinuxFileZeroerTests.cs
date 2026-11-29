namespace Bazaar.Server.SealedStorage.Linux.Tests;

public sealed class LinuxFileZeroerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-zero-" + Guid.NewGuid().ToString("N"));

    public LinuxFileZeroerTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task A_single_link_file_is_zeroed_in_place()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var path = Path.Combine(_dir, "one");
        await File.WriteAllTextAsync(path, "secret");

        Assert.Equal(WipeOutcome.Zeroed, new LinuxFileZeroer().Zero(path));

        Assert.All(await File.ReadAllBytesAsync(path), b => Assert.Equal(0, b));
    }

    [Fact]
    public async Task A_hard_linked_file_is_not_zeroed()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var a = Path.Combine(_dir, "a");
        var b = Path.Combine(_dir, "b");
        await File.WriteAllTextAsync(a, "keep me");
        File.CreateHardLink(b, a);

        Assert.Equal(WipeOutcome.DeletedShared, new LinuxFileZeroer().Zero(a));

        Assert.Equal("keep me", await File.ReadAllTextAsync(b));
    }

    [Fact]
    public async Task A_symlink_is_not_followed()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var target = Path.Combine(_dir, "target");
        await File.WriteAllTextAsync(target, "keep me");
        var link = Path.Combine(_dir, "link");
        File.CreateSymbolicLink(link, target);

        Assert.Equal(WipeOutcome.DeletedUnverified, new LinuxFileZeroer().Zero(link));

        Assert.Equal("keep me", await File.ReadAllTextAsync(target));
    }
}
