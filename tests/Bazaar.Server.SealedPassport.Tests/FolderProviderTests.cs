using Bazaar.Server.SealedPassport.Linux;
using Bazaar.Server.SealedPassport.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedPassport.Tests;

/// <summary>The OS folder providers (doc 61). The Linux mode check runs on Linux and macOS; the Windows DACL checks run only on Windows.</summary>
public sealed class FolderProviderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-folderprov-" + Guid.NewGuid().ToString("N"));

    public FolderProviderTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void The_linux_provider_creates_owner_only_folders_and_rejects_a_root_open_to_group_or_others()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix modes do not exist on Windows.");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var access = new LinuxSealedProfileFolderAccess();

        var made = Path.Combine(_dir, "a", "b");
        access.CreateOwnerOnly(made);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(made) & (UnixFileMode)0b111_111_111);
        Assert.Null(access.CheckRoot(made));

        var open = Path.Combine(_dir, "open");
        Directory.CreateDirectory(open);
        foreach (var mode in new[] { 0b111_101_000, 0b111_000_001, 0b111_010_010 })
        {
            File.SetUnixFileMode(open, (UnixFileMode)mode);
            Assert.Equal("The mount root is open to group or others.", access.CheckRoot(open));
        }
    }

    [Fact]
    public void The_linux_provider_registers_without_replacing_an_existing_provider()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISealedProfileFolderAccess>(new FakeAccess());
        services.AddSealedPassportLinux();

        using var provider = services.BuildServiceProvider();
        Assert.IsType<FakeAccess>(provider.GetRequiredService<ISealedProfileFolderAccess>());
        Assert.IsType<LinuxSealedProfileFolderAccess>(new ServiceCollection().AddSealedPassportLinux().BuildServiceProvider().GetRequiredService<ISealedProfileFolderAccess>());
    }

    [Fact]
    public void The_windows_root_acl_rule_allows_only_the_service_account_system_and_administrators()
    {
        HashSet<string> permitted = ["S-1-5-21-1", "S-1-5-18", "S-1-5-32-544"];

        Assert.True(RootAcl.IsOwnerOnly([("S-1-5-21-1", true), ("S-1-5-18", true), ("S-1-1-0", false)], permitted, out _));
        Assert.False(RootAcl.IsOwnerOnly([("S-1-5-21-1", true), ("S-1-1-0", true)], permitted, out var offender));
        Assert.Equal("S-1-1-0", offender);
    }

    [Fact]
    public void The_windows_provider_makes_an_owner_only_folder_that_passes_its_own_root_check()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows ACLs exist only on Windows.");
        var access = new WindowsSealedProfileFolderAccess();

        var made = Path.Combine(_dir, "root");
        access.CreateOwnerOnly(made);

        Assert.True(Directory.Exists(made));
        Assert.Null(access.CheckRoot(made));
    }

    private sealed class FakeAccess : ISealedProfileFolderAccess
    {
        public void CreateOwnerOnly(string path) => Directory.CreateDirectory(path);

        public string? CheckRoot(string root) => null;
    }
}
