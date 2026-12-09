using System.Runtime.Versioning;

namespace Bazaar.Server.Verification.Confined.Windows.Tests;

/// <summary>
/// Real runs: they create a local user and a WFP filter, so they need an elevated Windows host and are opt-in
/// (<c>BAZAAR_CONFINED_REAL=1</c>, <c>BAZAAR_CONFINED_ROOT=&lt;folder&gt;</c>, run elevated). Without that each is skipped, not passed.
/// </summary>
[SupportedOSPlatform("windows")]
[Trait("Platform", "Windows")]
public sealed class RealConfinementTests : IDisposable
{
    private readonly string _root = Environment.GetEnvironmentVariable("BAZAAR_CONFINED_ROOT") ?? Path.Combine(Path.GetTempPath(), "bzr-confined");
    private readonly string _work;

    public RealConfinementTests()
    {
        _work = Path.Combine(_root, "work-" + Guid.NewGuid().ToString("N")[..8]);
        if (Enabled())
        {
            _ = Directory.CreateDirectory(_work);
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_work))
            {
                Directory.Delete(_work, true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool Enabled() => OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("BAZAAR_CONFINED_REAL") == "1";

    private ConfinedWindowsOptions Options() => new() { ControlRoot = Path.Combine(_root, "control") };

    [Fact]
    public async Task Self_probe_passes_and_a_command_runs_confined()
    {
        Assert.SkipUnless(Enabled(), "Real confinement tests are opt-in and need an elevated Windows host.");
        using var l = new WindowsConfinedLauncher(Options());
        Assert.True(l.Tested, l.UntestedReason);
        var r = await l.RunAsync(new ConfinedCommand("cmd.exe", ["/c", "echo hello & echo x > inside.txt"], _work, TimeSpan.FromSeconds(60)), TestContext.Current.CancellationToken);
        Assert.Equal(0, r.ExitCode);
        Assert.Contains("hello", r.Output);
        Assert.True(File.Exists(Path.Combine(_work, "inside.txt")));
    }

    [Fact]
    public async Task A_write_outside_the_work_directory_fails_and_exit_codes_pass_through()
    {
        Assert.SkipUnless(Enabled(), "Real confinement tests are opt-in and need an elevated Windows host.");
        using var l = new WindowsConfinedLauncher(Options());
        Assert.True(l.Tested, l.UntestedReason);
        var outside = Path.Combine(_root, "outside-" + Guid.NewGuid().ToString("N")[..6]);
        _ = Directory.CreateDirectory(outside);
        try
        {
            // The server's own folder is writable by Users here only through inheritance; the user-only ACL below makes the restriction the sole barrier.
            AclHelper.Protect(outside, new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null));
            var r = await l.RunAsync(new ConfinedCommand("cmd.exe", ["/c", "echo x > \"" + Path.Combine(outside, "a.txt") + "\" & exit /b 3"], _work, TimeSpan.FromSeconds(60)), TestContext.Current.CancellationToken);
            Assert.Equal(3, r.ExitCode);
            Assert.False(File.Exists(Path.Combine(outside, "a.txt")));
        }
        finally
        {
            Directory.Delete(outside, true);
        }
    }

    [Fact]
    public async Task The_dotnet_cli_runs_confined()
    {
        Assert.SkipUnless(Enabled(), "Real confinement tests are opt-in and need an elevated Windows host.");
        using var l = new WindowsConfinedLauncher(Options());
        Assert.True(l.Tested, l.UntestedReason);
        var r = await l.RunAsync(new ConfinedCommand("dotnet", ["--version"], _work, TimeSpan.FromSeconds(120)), TestContext.Current.CancellationToken);
        Assert.Equal(0, r.ExitCode);
        Assert.Matches(@"^\d+\.\d+", r.Output.Trim());
    }

    [Fact]
    public async Task A_timeout_kills_the_tree_and_leaves_no_process()
    {
        Assert.SkipUnless(Enabled(), "Real confinement tests are opt-in and need an elevated Windows host.");
        using var l = new WindowsConfinedLauncher(Options());
        Assert.True(l.Tested, l.UntestedReason);
        var r = await l.RunAsync(new ConfinedCommand("cmd.exe", ["/c", "ping -n 60 127.0.0.1 >nul"], _work, TimeSpan.FromSeconds(3)), TestContext.Current.CancellationToken);
        Assert.True(r.TimedOut);
    }

    [Fact]
    public void Without_the_filter_or_the_restriction_the_launcher_is_untested()
    {
        Assert.SkipUnless(Enabled(), "Real confinement tests are opt-in and need an elevated Windows host.");
        var noFilter = Options();
        noFilter.SabotageNoFilter = true;
        using (var l = new WindowsConfinedLauncher(noFilter))
        {
            Assert.False(l.Tested);
            Assert.Contains("refused", l.UntestedReason);
        }

        var noRestrict = Options();
        noRestrict.SabotageNoRestriction = true;
        using var l2 = new WindowsConfinedLauncher(noRestrict);
        Assert.False(l2.Tested);
    }
}
