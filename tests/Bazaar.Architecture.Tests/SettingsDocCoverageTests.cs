using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Every setting key a design doc declares in a settings table must be registered by a module (a <c>SettingKey</c> declaration
/// under <c>src/</c>), or be listed in <c>settings-doc-baseline.txt</c>. The baseline holds the documented keys that are not
/// registered yet: ambiguous or conflicting ones, keys owned by threads in flight, and the rest of the backlog. It only shrinks:
/// a new documented key that nothing registers fails the build, and a listed key that is now registered (or no longer documented)
/// also fails, so the list is deleted as keys land. Settings must be registered by their owning module's contribution, never by
/// the host or the settings composition.
/// </summary>
public class SettingsDocCoverageTests
{
    private const string _baselineFile = "tests/Bazaar.Architecture.Tests/settings-doc-baseline.txt";

    /// <summary>A settings table row whose first cell is a backticked dotted key.</summary>
    private static readonly Regex _keyCell = new(@"^`([a-z][a-z0-9_]*(?:\.[a-z0-9_]+)+)`$", RegexOptions.CultureInvariant);

    /// <summary>
    /// A <c>SettingKey&lt;T&gt;</c> declaration, as a constructor call (<c>new SettingKey&lt;T&gt;("name", ...)</c>) or as a field
    /// (<c>SettingKey&lt;T&gt; Key = new(... "name", ...)</c>). The name is the first string argument.
    /// </summary>
    private static readonly Regex _declared = new(
        @"SettingKey<[^;=]+?>\s*(?:\w+\s*=\s*)?(?:new\s*)?\(\s*""([a-z][a-z0-9_.]*)""", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    [Fact]
    public void Every_documented_setting_key_is_registered_or_listed_in_the_baseline()
    {
        var unlisted = DocumentedKeys().Except(RegisteredKeys(), StringComparer.Ordinal)
            .Except(Baseline(), StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.True(unlisted.Count == 0,
            "Documented setting keys with no registration and no baseline entry (register them in the owning module's "
            + "contribution, or list them in settings-doc-baseline.txt with a reason):\n  " + string.Join("\n  ", unlisted));
    }

    [Fact]
    public void The_baseline_lists_only_documented_keys_that_are_still_unregistered()
    {
        var registered = RegisteredKeys();
        var documented = DocumentedKeys();
        var stale = Baseline()
            .Where(k => registered.Contains(k) || !documented.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.True(stale.Count == 0,
            "settings-doc-baseline.txt lists keys that are registered or no longer documented; delete those lines:\n  "
            + string.Join("\n  ", stale));
    }

    [Fact]
    public void The_baseline_has_no_repeated_entries()
    {
        var repeated = File.ReadAllLines(BaselinePath())
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .GroupBy(l => l, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        Assert.Empty(repeated);
    }

    /// <summary>Keys named in the first cell of a settings table in docs/design (a header cell of Key, Setting or Settings key).</summary>
    internal static HashSet<string> DocumentedKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "docs", "design"), "*.md"))
        {
            var headerIsKey = false;
            var firstHeader = true;
            foreach (var raw in File.ReadLines(file))
            {
                var line = raw.Trim();
                if (!line.StartsWith('|'))
                {
                    firstHeader = true;
                    headerIsKey = false;
                    continue;
                }

                var cells = line.Trim('|').Split('|').Select(c => c.Trim()).ToArray();
                if (firstHeader)
                {
                    headerIsKey = cells.Length > 0 && cells[0] is "Key" or "Setting" or "Settings key";
                    firstHeader = false;
                    continue;
                }

                if (cells.All(c => c.Length == 0 || c.All(ch => ch is '-' or ':')))
                {
                    continue;
                }

                if (headerIsKey && _keyCell.Match(cells[0]) is { Success: true } match)
                {
                    keys.Add(match.Groups[1].Value);
                }
            }
        }

        return keys;
    }

    /// <summary>Keys declared with <c>SettingKey</c> in the product source (src/).</summary>
    internal static HashSet<string> RegisteredKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            {
                continue;
            }

            foreach (Match match in _declared.Matches(File.ReadAllText(file)))
            {
                keys.Add(match.Groups[1].Value);
            }
        }

        return keys;
    }

    private static HashSet<string> Baseline() =>
        new(File.ReadAllLines(BaselinePath())
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#')), StringComparer.Ordinal);

    private static string BaselinePath() => Path.Combine(RepoPaths.Root, _baselineFile);
}
