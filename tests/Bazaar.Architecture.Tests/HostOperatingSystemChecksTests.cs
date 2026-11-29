using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Shrink-only guard: the host never branches on the operating system. OS-specific behaviour is registered by OS providers
/// (Providers.Windows, Providers.Linux, and their siblings) behind their own platform guards, and the consuming feature fails closed
/// when nothing is registered (decided 2026-11-29; docs/design/40). Each host source file that still calls <c>OperatingSystem.Is*</c>
/// is listed in <c>host-os-check-baseline.txt</c>. The list only shrinks: a new call is a failure, and a cleared file must leave the list.
/// </summary>
public sealed class HostOperatingSystemChecksTests
{
    private const string _baseline = "tests/Bazaar.Architecture.Tests/host-os-check-baseline.txt";

    /// <summary>Named hosts and the core kernel: they compose modules, so the rule applies to them.</summary>
    internal static readonly string[] HostProjects = ["Bazaar.Server", "Bazaar.Server.Host", "Bazaar.Server.Setup.Host", "Bazaar.Admin"];

    // Matches a call (OperatingSystem.IsLinux()) and a method group (new OsLimitedComponent(x, OperatingSystem.IsLinux)).
    private static readonly Regex _osCheck = new(@"\bOperatingSystem\.Is\w+\b", RegexOptions.CultureInvariant);

    /// <summary>Repo-relative paths of host source files that call <c>OperatingSystem.Is*</c>.</summary>
    internal static IEnumerable<string> HostOsCheckOffenders(IEnumerable<(string Path, string Text)> sources) =>
        sources
            .Where(s => _osCheck.IsMatch(s.Text))
            .Select(s => s.Path.Replace('\\', '/'))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    private static IEnumerable<string> Offenders() =>
        HostOsCheckOffenders(ArchitectureRules.SourceFiles(HostProjects
            .Select(p => Path.Combine(RepoPaths.Root, "src", p))
            .Where(Directory.Exists)));

    private static HashSet<string> Baseline() =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, _baseline))
            .Select(l => l.Trim().Replace('\\', '/'))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void No_new_host_os_check() =>
        Assert.Empty(Offenders().Where(o => !Baseline().Contains(o)).ToArray());

    [Fact]
    public void Host_os_check_baseline_has_no_stale_entries()
    {
        var current = Offenders().ToHashSet(StringComparer.Ordinal);
        var stale = Baseline().Where(b => !current.Contains(b)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(stale.Length == 0, "Remove these lines from host-os-check-baseline.txt (no longer offend):\n" + string.Join('\n', stale));
    }

    [Fact]
    public void Predicate_flags_os_checks_in_host_sources_only()
    {
        Assert.Equal(["src/Bazaar.Server.Host/A.cs"], HostOsCheckOffenders([
            ("src/Bazaar.Server.Host/A.cs", "if (OperatingSystem.IsWindows()) return;"),
            ("src/Bazaar.Server.Host/B.cs", "var x = RuntimeInformation.OSDescription;"),
            ("src/Bazaar.Server.Host/C.cs", "class C { }"),
        ]).ToArray());
    }
}
