using System.Runtime.CompilerServices;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// The steps of the end-to-end path that cannot run yet. Doc 34 says no skip: a skipped test passes without proving anything.
/// So each open gap is tracked in GAPS.md and these tests fail if a gap loses its row, which keeps the list the owner reads
/// honest. A gap leaves this file the day its feature lands and a real end-to-end test replaces it.
/// </summary>
public sealed class GapTests
{
    private static readonly string _gapsFile = Path.Combine(Path.GetDirectoryName(SourceFile())!, "GAPS.md");

    private static string SourceFile([CallerFilePath] string path = "") => path;

    [Fact]
    public void Gap1_a_clean_install_starts_with_bundled_postgres() => AssertTracked(1, "first-run install");

    [Fact]
    public void Gap2_the_owner_creates_a_company_with_an_agent() => AssertTracked(2, "nothing creates a second agent");

    [Fact]
    public void Gap4_the_gui_shell_screens_run_headless_against_a_real_server() => AssertTracked(4, "Avalonia sign-in screen");

    [Fact]
    public void Gap13_a_repeat_sign_in_with_the_same_passkey_is_refused() => AssertTracked(13, "cannot sign in again on the same device");

    [Fact]
    public void Gap5_an_agent_picks_up_a_board_card_and_finishes_it() => AssertTracked(5, "BoardTaskTests");

    private static void AssertTracked(int gap, string phrase)
    {
        var row = File.ReadLines(_gapsFile).FirstOrDefault(l => l.StartsWith($"| {gap} |", StringComparison.Ordinal));
        Assert.True(row is not null, $"GAPS.md has no row for gap {gap}. Either the gap is closed (replace this test with a real end-to-end test) or the row was dropped.");
        Assert.Contains(phrase, row, StringComparison.Ordinal);
    }
}
