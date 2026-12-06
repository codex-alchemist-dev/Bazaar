using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmMounts.Linux;
using Bazaar.Server.VmMounts.Windows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmMounts.Probes.Tests;

public sealed class ProbeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bazaar-probe-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Write(string name)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "x");
        return path;
    }

    private static IHardLinkProbe ProbeForThisOs() => OperatingSystem.IsWindows() ? new WindowsHardLinkProbe() : new LinuxHardLinkProbe();

    [Fact]
    public void A_plain_file_has_one_link_and_a_hard_link_makes_it_two()
    {
        var probe = ProbeForThisOs();
        var original = Write("a.txt");
        Assert.Equal(1, probe.GetLinkCount(original));

        var link = Path.Combine(_dir, "b.txt");
        File.CreateHardLink(link, original);

        Assert.Equal(2, probe.GetLinkCount(original));
        Assert.Equal(2, probe.GetLinkCount(link));
    }

    [Fact]
    public void A_missing_file_and_a_directory_answer_unknown()
    {
        var probe = ProbeForThisOs();

        Assert.Null(probe.GetLinkCount(Path.Combine(_dir, "missing.txt")));
        Assert.Null(probe.GetLinkCount(_dir));
        Assert.Null(probe.GetLinkCount(""));
    }

    [Fact]
    public void A_symbolic_link_is_not_followed()
    {
        var probe = ProbeForThisOs();
        var target = Write("target.txt");
        var link = Path.Combine(_dir, "sym.txt");
        try
        {
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return; // Windows without the symlink privilege: nothing to test.
        }

        Assert.Null(probe.GetLinkCount(link));
        Assert.Equal(1, probe.GetLinkCount(target));
    }

    [Fact]
    public void A_file_the_process_cannot_reach_answers_unknown()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
            return; // root bypasses the mode bits; Windows has no mode bits here.
        var probe = new LinuxHardLinkProbe();
        var sub = Directory.CreateDirectory(Path.Combine(_dir, "locked"));
        File.WriteAllText(Path.Combine(sub.FullName, "f.txt"), "x");
        File.SetUnixFileMode(sub.FullName, UnixFileMode.None);
        try
        {
            Assert.Null(probe.GetLinkCount(Path.Combine(sub.FullName, "f.txt")));
        }
        finally
        {
            File.SetUnixFileMode(sub.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void The_component_of_the_other_OS_registers_nothing_and_this_OS_registers_its_probe()
    {
        var configuration = new ConfigurationBuilder().Build();
        var linux = new ServiceCollection();
        new VmMountsLinuxComponent().AddServices(linux, configuration);
        var windows = new ServiceCollection();
        new VmMountsWindowsComponent().AddServices(windows, configuration);

        Assert.Equal(OperatingSystem.IsLinux(), linux.Any(d => d.ServiceType == typeof(IHardLinkProbe) && d.ImplementationType == typeof(LinuxHardLinkProbe)));
        Assert.Equal(OperatingSystem.IsWindows(), windows.Any(d => d.ServiceType == typeof(IHardLinkProbe) && d.ImplementationType == typeof(WindowsHardLinkProbe)));
    }

    [Fact]
    public void The_Windows_probe_answers_unknown_off_Windows()
    {
        if (OperatingSystem.IsWindows())
            return;
        Assert.Null(new WindowsHardLinkProbe().GetLinkCount(Write("w.txt")));
    }
}
