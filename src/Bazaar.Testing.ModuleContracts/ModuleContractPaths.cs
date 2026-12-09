namespace Bazaar.Testing.ModuleContracts;

/// <summary>Locates committed module contract files from the repository root, so tests work from any build output.</summary>
public static class ModuleContractPaths
{
    private const string SolutionFile = "Bazaar.slnx";

    /// <summary>The committed API baseline for a project: <c>src/&lt;project&gt;/api/&lt;project&gt;.api.txt</c>.</summary>
    public static string ApiSnapshot(string projectName) =>
        Path.Combine(RepositoryRoot(), "src", projectName, "api", projectName + ".api.txt");

    /// <summary>Walks up from the test binaries to the directory holding <c>Bazaar.slnx</c>.</summary>
    public static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, SolutionFile)))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException($"No {SolutionFile} above {AppContext.BaseDirectory}.");
    }
}
