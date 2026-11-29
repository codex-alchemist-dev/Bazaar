namespace Bazaar.Architecture.Tests;

/// <summary>
/// Freeze for every shrink-only baseline in this folder. <c>baseline-counts.txt</c> records each file's entry count. A baseline
/// that grows past its recorded count fails the build, so a new entry cannot be added by editing the baseline file. A baseline that
/// shrinks below its record also fails, until the record is lowered in the same PR, so the record tracks the real count. The record
/// only ever goes down.
/// </summary>
public class BaselineCountRatchetTests
{
    private const string _countsFile = "tests/Bazaar.Architecture.Tests/baseline-counts.txt";

    /// <summary>Recorded entry count per baseline file name (without the .txt extension).</summary>
    internal static Dictionary<string, int> Recorded(IEnumerable<string> lines)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in lines.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            counts[parts[0]] = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
        }
        return counts;
    }

    /// <summary>Entry count of a baseline file: non-blank, non-comment lines.</summary>
    internal static int EntryCount(IEnumerable<string> lines) =>
        lines.Select(l => l.Trim()).Count(l => l.Length > 0 && !l.StartsWith('#'));

    /// <summary>Human-readable findings: files that grew past their record, and files whose record must be lowered.</summary>
    internal static (List<string> Grew, List<string> MustLower) Compare(IReadOnlyDictionary<string, int> recorded, IReadOnlyDictionary<string, int> actual)
    {
        var grew = new List<string>();
        var lower = new List<string>();
        foreach (var (name, count) in actual.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!recorded.TryGetValue(name, out var record))
            {
                grew.Add($"{name}: not recorded in baseline-counts.txt (has {count} entries)");
            }
            else if (count > record)
            {
                grew.Add($"{name}: {count} entries, recorded {record}");
            }
            else if (count < record)
            {
                lower.Add($"{name}: {count} entries, recorded {record}");
            }
        }
        return (grew, lower);
    }

    private static Dictionary<string, int> ActualCounts() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "tests/Bazaar.Architecture.Tests"), "*-baseline.txt")
            .ToDictionary(
                f => Path.GetFileNameWithoutExtension(f),
                f => EntryCount(File.ReadAllLines(f)),
                StringComparer.Ordinal);

    private static Dictionary<string, int> RecordedCounts() =>
        Recorded(File.ReadAllLines(Path.Combine(RepoPaths.Root, _countsFile)));

    [Fact]
    public void No_baseline_grows_past_its_recorded_count()
    {
        var (grew, _) = Compare(RecordedCounts(), ActualCounts());

        Assert.True(
            grew.Count == 0,
            "Baselines only shrink. Remove the new entry (give the module a manifest or Abstractions project instead):\n"
            + string.Join('\n', grew));
    }

    [Fact]
    public void Recorded_count_is_lowered_when_a_baseline_shrinks()
    {
        var (_, lower) = Compare(RecordedCounts(), ActualCounts());

        Assert.True(
            lower.Count == 0,
            "Lower the count in tests/Bazaar.Architecture.Tests/baseline-counts.txt to match the baseline you shrank:\n"
            + string.Join('\n', lower));
    }

    /// <summary>Seeded self-check: growth and an unrecorded file are flagged, a shrink is flagged as needing a lowered record, and equal counts pass.</summary>
    [Fact]
    public void Seeded_counts_flag_growth_and_unlowered_records()
    {
        var recorded = new Dictionary<string, int> { ["a"] = 3, ["b"] = 2, ["c"] = 1 };
        var actual = new Dictionary<string, int> { ["a"] = 4, ["b"] = 1, ["c"] = 1, ["d"] = 1 };

        var (grew, lower) = Compare(recorded, actual);

        Assert.Equal(["a: 4 entries, recorded 3", "d: not recorded in baseline-counts.txt (has 1 entries)"], grew);
        Assert.Equal(["b: 1 entries, recorded 2"], lower);
        Assert.Equal(new Dictionary<string, int> { ["x"] = 2 }, Recorded(["# header", "x 2"]));
        Assert.Equal(2, EntryCount(["# header", "", "one", "two"]));
    }
}
