using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Day-zero rule (CLAUDE.md, owner 2026-11-29): code and test against the current LTS, the current stable and the next preview at the same
/// time. Every library project under <c>src/</c> takes its target frameworks from
/// <c>$(BazaarLibraryTargetFrameworks)</c> in <c>Directory.Build.props</c> (net11.0 current stable, plus the net12.0 preview leg with <c>IncludeNet12</c>;
/// owner, 2026-11-30: net10 is no longer a target). Executables, hosts and heads stay on one framework, and a few named
/// projects are exempt with a documented reason. Projects not converted yet sit in <c>library-target-frameworks-baseline.txt</c>, which
/// only shrinks. Docs: docs/ci.md, "Target frameworks".
/// </summary>
public sealed class LibraryTargetFrameworkTests
{
    private const string _baseline = "tests/Bazaar.Architecture.Tests/library-target-frameworks-baseline.txt";

    /// <summary>Named exceptions with the reason. Adding a line here needs the owner's approval; the list is not a baseline.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Exceptions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Bazaar.Wire.Generators"] = "Roslyn source generator: must target netstandard2.0 to load inside the compiler.",
        ["Bazaar.Client.Android"] = "Android head: the Android workload fixes its framework.",
        ["Bazaar.Client.Transport.AndroidHttp3.Android.Head"] = "Android head: the Android workload fixes its framework.",
    };

    private static readonly Regex _tfms = new("<TargetFrameworks?>([^<]*)</TargetFrameworks?>", RegexOptions.CultureInvariant);
    private static readonly Regex _outputType = new("<OutputType>\\s*(Exe|WinExe)\\s*</OutputType>", RegexOptions.CultureInvariant);

    /// <summary>True for a project that is a library for this rule: not an executable, not a web host.</summary>
    internal static bool IsLibrary(string csproj) =>
        !_outputType.IsMatch(csproj) && !csproj.Contains("Sdk=\"Microsoft.NET.Sdk.Web\"", StringComparison.Ordinal);

    private static readonly string[] _properties =
    [
        "$(BazaarLibraryTargetFrameworks)", "$(BazaarWindowsLibraryTargetFrameworks)", "$(BazaarWinRtLibraryTargetFrameworks)",
    ];

    /// <summary>
    /// True when the project takes its target frameworks from the shared day-zero property, so the .NET 12 leg (<c>-p:IncludeNet12=true</c>)
    /// reaches it. A literal list that names net11.0 and net12.0 also passes.
    /// </summary>
    internal static bool UsesDayZeroFrameworks(string csproj)
    {
        var m = _tfms.Match(csproj);
        if (!m.Success)
        {
            return false;
        }

        var value = m.Groups[1].Value.Trim();
        if (_properties.Contains(value, StringComparer.Ordinal))
        {
            return true;
        }

        var list = value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return list.Any(t => t.StartsWith("net11.0", StringComparison.Ordinal))
            && list.Any(t => t.StartsWith("net12.0", StringComparison.Ordinal))
            && !list.Any(t => t.StartsWith("net10.0", StringComparison.Ordinal));
    }

    private static IEnumerable<(string Name, string Text)> Libraries() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .Select(f => (Name: Path.GetFileNameWithoutExtension(f), Text: File.ReadAllText(f)))
            .Where(p => IsLibrary(p.Text) && !Exceptions.ContainsKey(p.Name));

    private static IEnumerable<string> Offenders() =>
        Libraries().Where(p => !UsesDayZeroFrameworks(p.Text)).Select(p => p.Name).Order(StringComparer.Ordinal);

    private static HashSet<string> Baseline() =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, _baseline))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void Every_library_takes_the_day_zero_target_frameworks()
    {
        var baseline = Baseline();
        var fresh = Offenders().Where(o => !baseline.Contains(o)).ToArray();
        Assert.True(
            fresh.Length == 0,
            "Library projects must use <TargetFrameworks>$(BazaarLibraryTargetFrameworks)</TargetFrameworks> (net11.0, plus net12.0 with IncludeNet12; CLAUDE.md day-zero rule). Offenders:\n"
            + string.Join('\n', fresh));
    }

    [Fact]
    public void Library_target_framework_baseline_has_no_stale_entries()
    {
        var current = Offenders().ToHashSet(StringComparer.Ordinal);
        var stale = Baseline().Where(b => !current.Contains(b)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(stale.Length == 0, "Remove these lines from library-target-frameworks-baseline.txt (already converted):\n" + string.Join('\n', stale));
    }

    [Fact]
    public void Predicates_classify_seeded_projects()
    {
        const string Single = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>";
        const string Multi = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>$(BazaarLibraryTargetFrameworks)</TargetFrameworks></PropertyGroup></Project>";
        const string Win = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>$(BazaarWindowsLibraryTargetFrameworks)</TargetFrameworks></PropertyGroup></Project>";
        const string Literal = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net11.0;net12.0</TargetFrameworks></PropertyGroup></Project>";
        const string Old = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net10.0;net11.0</TargetFrameworks></PropertyGroup></Project>";
        const string Exe = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>";
        const string Web = "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>";

        Assert.False(UsesDayZeroFrameworks(Single));
        Assert.True(UsesDayZeroFrameworks(Multi));
        Assert.True(UsesDayZeroFrameworks(Win));
        Assert.True(UsesDayZeroFrameworks(Literal));
        Assert.False(UsesDayZeroFrameworks(Old));
        Assert.True(IsLibrary(Single));
        Assert.False(IsLibrary(Exe));
        Assert.False(IsLibrary(Web));
    }
}
