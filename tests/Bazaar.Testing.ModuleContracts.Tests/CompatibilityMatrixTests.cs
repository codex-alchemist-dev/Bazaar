using Bazaar.Testing.ModuleContracts;

namespace Bazaar.Testing.ModuleContracts.Tests;

public sealed class CompatibilityMatrixTests
{
    private static readonly ModuleApiVersion Api1 = new(1, 0, 0);

    [Fact]
    public void Output_is_stable_regardless_of_input_order()
    {
        var pg = new Dictionary<string, string> { ["postgresql"] = "18.6.0", ["pgvector"] = "0.8.0" };
        var a = new MatrixEntry("Kodo", "1.0.0", "0.2.0+abc1234", Api1, pg, true);
        var b = new MatrixEntry("Backup", "1.0.0", "0.2.0+abc1234", Api1, new Dictionary<string, string>(), false);

        var forward = CompatibilityMatrix.Render([a, b]);
        var reverse = CompatibilityMatrix.Render([b, a]);

        Assert.Equal(forward, reverse);
    }

    [Fact]
    public void Rows_are_sorted_and_dependencies_are_listed_by_id()
    {
        var entry = new MatrixEntry(
            "Kodo", "1.0.0", "0.2.0", Api1,
            new Dictionary<string, string> { ["pgvector"] = "0.8.0", ["postgresql"] = "18.6.0" },
            true);

        var text = CompatibilityMatrix.Render([entry]);

        Assert.Equal(
            CompatibilityMatrix.HeaderLine + "\n"
            + "| --- | --- | --- | --- | --- | --- |\n"
            + "| Kodo | 1.0.0 | 0.2.0 | 1.0.0 | pgvector=0.8.0; postgresql=18.6.0 | yes |\n",
            text);
    }

    [Fact]
    public void Module_with_no_dependencies_shows_none()
    {
        var entry = new MatrixEntry("Backup", "1.0.0", "0.2.0", Api1, new Dictionary<string, string>(), false);

        Assert.Contains("| none | no |", CompatibilityMatrix.Render([entry]), StringComparison.Ordinal);
    }
}
