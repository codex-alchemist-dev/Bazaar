namespace Bazaar.Server.SealedBootstrap.Tests;

/// <summary>The Linux identity provider (statx) answers for the file, not the name: hard links match, separate files do not.</summary>
public sealed class LinuxFileIdentityReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-file-identity-" + Guid.NewGuid().ToString("N"));

    public LinuxFileIdentityReaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Two_hard_links_to_one_file_report_equal_identity()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "statx is Linux only.");
        var path = Path.Combine(_dir, "db.txt");
        var alias = Path.Combine(_dir, "alias.txt");
        File.WriteAllText(path, "one");
        Link(path, alias);
        var reader = new LinuxFileIdentityReader();

        var first = reader.FromPath(path);
        var second = reader.FromPath(alias);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.True(first.Value.IsSameFile(second.Value));
        Assert.Equal(2UL, first.Value.Links);
        Assert.True(first.Value.IsRegularFile);

        using var file = File.Open(alias, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Assert.True(reader.FromOpenFile(file)?.IsSameFile(first.Value));
    }

    [Fact]
    public void Two_separate_files_report_different_identity()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "statx is Linux only.");
        var first = Path.Combine(_dir, "a.txt");
        var second = Path.Combine(_dir, "b.txt");
        File.WriteAllText(first, "same text");
        File.WriteAllText(second, "same text");
        var reader = new LinuxFileIdentityReader();

        var a = reader.FromPath(first);
        var b = reader.FromPath(second);

        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.False(a.Value.IsSameFile(b.Value));
        Assert.Equal(1UL, a.Value.Links);
    }

    [Fact]
    public void A_missing_path_has_no_identity()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "statx is Linux only.");
        Assert.Null(new LinuxFileIdentityReader().FromPath(Path.Combine(_dir, "absent.txt")));
    }

    [Fact]
    public void A_group_writable_directory_is_reported_and_a_private_one_is_not()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "POSIX modes are Linux only here.");
        var reader = new LinuxFileIdentityReader();
        var shared = Path.Combine(_dir, "shared");
        var closed = Path.Combine(_dir, "closed");
        Directory.CreateDirectory(shared);
        Directory.CreateDirectory(closed);
        // Set the modes explicitly: the umask would otherwise strip the group write bit from a mode given at creation.
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(shared, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupWrite);
            File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.True(reader.IsDirectoryWritableByOthers(shared));
        Assert.False(reader.IsDirectoryWritableByOthers(closed));
    }

    private static void Link(string target, string alias)
    {
        using var ln = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ln", [target, alias]) { UseShellExecute = false });
        ln!.WaitForExit();
        Assert.Equal(0, ln.ExitCode);
    }
}
