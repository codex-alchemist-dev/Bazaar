using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// No Fake*, InMemory*, NoOp* or Null* implementation is registered in production composition (a dependency-injection registration
/// under src). A registration names its implementation as the last generic argument (<c>AddSingleton&lt;IFoo, InMemoryFoo&gt;()</c>),
/// the single generic argument (<c>AddSingleton&lt;InMemoryFoo&gt;()</c>), or the type of an <c>X.Instance</c> argument
/// (<c>TryAddSingleton&lt;IFoo&gt;(NullFoo.Instance)</c>). A forwarder lambda (<c>sp =&gt; sp.GetRequiredService&lt;InMemoryFoo&gt;()</c>)
/// is not a registration of InMemoryFoo. Framework <c>NullLogger</c> types are exempt. Existing offenders are listed in
/// <c>fake-in-production-baseline.txt</c> by repo path and implementation name; the list only shrinks. The scan is regex-based.
/// </summary>
public sealed class NoFakeInProductionCompositionTests
{
    private const string _baselineFile = "tests/Bazaar.Architecture.Tests/fake-in-production-baseline.txt";

    /// <summary>A generic registration call (Add or TryAdd, optionally Keyed, then Singleton, Scoped or Transient), capturing its generic arguments and the text after the '('.</summary>
    private static readonly Regex _genericRegistration = new(
        @"\b(?:TryAdd|Add)(?:Keyed)?(?:Singleton|Scoped|Transient)\s*<(?<args>[^;()]{1,300}?)>\s*\((?<rest>[^;]{0,200})",
        RegexOptions.CultureInvariant);

    /// <summary>A non-generic registration whose first argument is an X.Instance singleton.</summary>
    private static readonly Regex _instanceRegistration = new(
        @"\b(?:TryAdd|Add)(?:Keyed)?(?:Singleton|Scoped|Transient)\s*\(\s*(?<type>[\w.]+)\.Instance\b",
        RegexOptions.CultureInvariant);

    /// <summary>An X.Instance argument at the start of a registration's arguments.</summary>
    private static readonly Regex _instanceArgument = new(@"^\s*(?<type>[\w.]+)\.Instance\b", RegexOptions.CultureInvariant);

    private static readonly Regex _fakeName = new(@"^(?:Fake|InMemory|NoOp|Null)[A-Za-z0-9_]*$", RegexOptions.CultureInvariant);

    /// <summary>Framework null loggers. They are the standard fallback, not a fake in production.</summary>
    private static readonly string[] _frameworkNulls = ["NullLogger", "NullLoggerFactory", "NullLoggerProvider"];

    /// <summary>True for a test source path (a Tests or tests folder, or a *.Tests project), which the registration scan skips.</summary>
    internal static bool IsTestPath(string path)
    {
        var p = path.Replace('\\', '/');
        return p.Split('/').Any(s => s.Equals("Tests", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when a type name is a fake-style implementation that production composition must not register.</summary>
    internal static bool IsFakeName(string typeName) =>
        _fakeName.IsMatch(typeName) && !_frameworkNulls.Contains(typeName, StringComparer.Ordinal);

    /// <summary>The last name segment of a type reference: generic arguments and namespace removed.</summary>
    private static string LastName(string typeReference)
    {
        var t = typeReference.Trim();
        var generic = t.IndexOf('<');
        if (generic >= 0)
        {
            t = t[..generic];
        }

        return t[(t.LastIndexOf('.') + 1)..].Trim();
    }

    /// <summary>Splits a generic argument list at the commas outside angle brackets.</summary>
    private static List<string> SplitGenericArguments(string list)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < list.Length; i++)
        {
            if (list[i] == '<')
            {
                depth++;
            }
            else if (list[i] == '>')
            {
                depth--;
            }
            else if (list[i] == ',' && depth == 0)
            {
                parts.Add(list[start..i]);
                start = i + 1;
            }
        }

        parts.Add(list[start..]);
        return parts;
    }

    /// <summary>Implementation type names that a source text registers: the last generic argument, and the type of an X.Instance argument.</summary>
    internal static IEnumerable<string> RegisteredImplementations(string text)
    {
        foreach (Match registration in _genericRegistration.Matches(text))
        {
            var arguments = SplitGenericArguments(registration.Groups["args"].Value);
            if (arguments.Count > 0)
            {
                yield return LastName(arguments[^1]);
            }

            if (_instanceArgument.Match(registration.Groups["rest"].Value) is { Success: true } instance)
            {
                yield return LastName(instance.Groups["type"].Value);
            }
        }

        foreach (Match registration in _instanceRegistration.Matches(text))
        {
            yield return LastName(registration.Groups["type"].Value);
        }
    }

    /// <summary>Entry keys (<c>path:ImplType</c>) for fake-style implementations registered in production source, in name order.</summary>
    internal static IEnumerable<string> FakeRegistrationOffenders(IEnumerable<(string Path, string Text)> sources)
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (path, text) in sources)
        {
            if (IsTestPath(path))
            {
                continue;
            }

            var file = path.Replace('\\', '/');
            foreach (var implementation in RegisteredImplementations(text).Where(IsFakeName).Distinct(StringComparer.Ordinal))
            {
                keys.Add($"{file}:{implementation}");
            }
        }

        return keys;
    }

    private static IEnumerable<(string Path, string Text)> ProductionSources() =>
        ArchitectureRules.SourceFiles(
            Directory.EnumerateDirectories(Path.Combine(RepoPaths.Root, "src"))
                .Where(d => !Path.GetFileName(d).EndsWith(".Tests", StringComparison.Ordinal)))
        .Where(s => !IsTestPath(s.Path));

    private static HashSet<string> Baseline() =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, _baselineFile))
            .Select(l => l.Trim().Replace('\\', '/'))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> CurrentOffenders() => FakeRegistrationOffenders(ProductionSources());

    /// <summary>A fake registered in production composition is a new violation unless its entry is already in the baseline.</summary>
    [Fact]
    public void No_new_fake_in_production_composition()
    {
        var baseline = Baseline();
        var added = CurrentOffenders().Where(o => !baseline.Contains(o)).ToArray();

        Assert.True(
            added.Length == 0,
            "Production composition must register the real implementation, not a Fake*, InMemory*, NoOp* or Null* type. "
            + "Move the fake behind a test-only registration or implement the real provider. New offenders:\n" + string.Join('\n', added));
    }

    /// <summary>The baseline must only shrink. An entry that no longer offends needs its line removed.</summary>
    [Fact]
    public void Fake_in_production_baseline_has_no_stale_entries()
    {
        var current = CurrentOffenders().ToHashSet(StringComparer.Ordinal);
        var stale = Baseline().Where(b => !current.Contains(b)).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            stale.Length == 0,
            "Remove these lines from tests/Bazaar.Architecture.Tests/fake-in-production-baseline.txt (no longer registered in production):\n"
            + string.Join('\n', stale));
    }

    /// <summary>Seeded self-check: the generic, Instance and two-argument forms are flagged; framework nulls, test-named paths and forwarders are not.</summary>
    [Fact]
    public void Seeded_predicate_flags_fake_registrations_and_ignores_framework_and_forwarders()
    {
        var sources = new (string Path, string Text)[]
        {
            ("src/Bazaar.Seeded/Composition.cs", "services.TryAddSingleton<IFoo, InMemoryFoo>();"),
            ("src/Bazaar.Seeded/Instance.cs", "services.TryAddSingleton<IFoo>(NullFoo.Instance);"),
            ("src/Bazaar.Seeded/Bare.cs", "services.AddSingleton(NoOpBar.Instance);\nservices.AddScoped<FakeClock>();"),
            ("src/Bazaar.Seeded/Logging.cs", "services.TryAddSingleton<ILogger>(NullLogger.Instance);\nservices.TryAddSingleton<ILoggerFactory, NullLoggerFactory>();"),
            ("src/Bazaar.Seeded/Forwarder.cs", "services.TryAddSingleton<IFoo>(sp => sp.GetRequiredService<InMemoryFoo>());"),
            ("src/Bazaar.Seeded/Real.cs", "services.TryAddSingleton<IRealFoo, RealFoo>();"),
            ("src/Bazaar.Seeded.Tests/Fake.cs", "services.TryAddSingleton<IFoo, FakeFoo>();"),
            ("tests/Bazaar.Seeded/Fake.cs", "services.TryAddSingleton<IFoo, FakeFoo>();"),
        };

        Assert.Equal(
            [
                "src/Bazaar.Seeded/Bare.cs:FakeClock",
                "src/Bazaar.Seeded/Bare.cs:NoOpBar",
                "src/Bazaar.Seeded/Composition.cs:InMemoryFoo",
                "src/Bazaar.Seeded/Instance.cs:NullFoo",
            ],
            FakeRegistrationOffenders(sources).ToArray());

        Assert.True(IsFakeName("InMemoryFoo") && IsFakeName("NullFoo") && IsFakeName("FakeClock") && IsFakeName("NoOpBar"));
        Assert.False(IsFakeName("NullLogger") || IsFakeName("NullLoggerFactory") || IsFakeName("RealFoo"));
    }
}
