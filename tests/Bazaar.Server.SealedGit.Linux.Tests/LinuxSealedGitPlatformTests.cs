using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedGit.Linux.Tests;

[SupportedOSPlatform("linux")]
public sealed class LinuxSealedGitPlatformTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-sealedgit-linux-" + Guid.NewGuid().ToString("N"));

    public LinuxSealedGitPlatformTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void CreateOwnerOnly_makes_a_mode_0700_folder_at_creation()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        var path = Path.Combine(_dir, "owner");

        new LinuxSealedGitPlatform().CreateOwnerOnly(path);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(path));
    }

    [Fact]
    public void LinkCount_is_one_for_a_plain_file_and_two_after_a_hard_link()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        var file = Path.Combine(_dir, "a.txt");
        var other = Path.Combine(_dir, "b.txt");
        File.WriteAllText(file, "x");
        var platform = new LinuxSealedGitPlatform();
        Assert.Equal(1, platform.LinkCount(file));

        using var ln = Process.Start(new ProcessStartInfo("ln") { ArgumentList = { file, other }, UseShellExecute = false })!;
        ln.WaitForExit();
        Assert.Equal(0, ln.ExitCode);

        Assert.Equal(2, platform.LinkCount(file));
        Assert.Equal(2, platform.LinkCount(other));
    }

    [Fact]
    public void IsOwnerOnly_detects_group_and_other_access()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        var platform = new LinuxSealedGitPlatform();
        var tight = Path.Combine(_dir, "tight");
        var loose = Path.Combine(_dir, "loose");
        platform.CreateOwnerOnly(tight);
        Directory.CreateDirectory(loose);
        File.SetUnixFileMode(loose, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead);

        Assert.True(platform.IsOwnerOnly(tight));
        Assert.False(platform.IsOwnerOnly(loose));
    }

    [Fact]
    public void LinkCount_is_unknown_for_a_missing_file()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");

        Assert.Equal(int.MaxValue, new LinuxSealedGitPlatform().LinkCount(Path.Combine(_dir, "none")));
    }

    [Fact]
    public void The_platform_keeps_unix_file_modes()
    {
        Assert.True(new LinuxSealedGitPlatform().SupportsUnixFileModes);
    }

    [Fact]
    public void The_component_registers_the_platform_only_on_Linux()
    {
        var services = new ServiceCollection();

        new LinuxSealedGitComponent().AddServices(services, new ConfigurationBuilder().Build());

        Assert.Equal(OperatingSystem.IsLinux(), services.Any(d => d.ServiceType == typeof(ISealedGitPlatform)));
    }
}
