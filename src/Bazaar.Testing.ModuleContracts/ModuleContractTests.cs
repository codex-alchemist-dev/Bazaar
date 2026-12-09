using System.Reflection;
using Bazaar.Server.Modules.Health;
using Xunit;

namespace Bazaar.Testing.ModuleContracts;

/// <summary>
/// Base contract tests every module inherits (doc 49 section 8). A module's test project derives from one of these and
/// overrides the abstract members. Each test is a fact, so a module that breaks the contract fails its own build.
/// </summary>
public abstract class ModuleHealthContractTests
{
    /// <summary>The manifest's health declaration for the module under test.</summary>
    protected abstract ModuleHealthDeclaration Declaration { get; }

    [Fact]
    public void DeclaresAllFourHealthProbes()
    {
        var result = ModuleHealthContractValidator.Validate(Declaration);

        Assert.True(result.IsValid, string.Join(" ", result.Problems));
        Assert.Empty(result.MissingProbes);
    }
}

/// <summary>
/// Base API-surface tests. The module names its assembly, its API version and the committed snapshot file (by
/// convention <c>api/&lt;ProjectName&gt;.api.txt</c> beside its csproj). The committed file is the baseline. The tests check that
/// the live surface matches it, that the SemVer gate passes against it, and that shims point at live members.
/// Set <c>BAZAAR_UPDATE_API=1</c> when running the tests to rewrite the snapshot after a deliberate, version-bumped change.
/// </summary>
public abstract class ModuleApiSurfaceContractTests
{
    /// <summary>The module's compiled assembly, whose public surface is under contract.</summary>
    protected abstract Assembly ModuleAssembly { get; }

    /// <summary>The module API version this build targets.</summary>
    protected abstract ModuleApiVersion ApiVersion { get; }

    /// <summary>Path of the committed snapshot file, by convention <c>api/&lt;ProjectName&gt;.api.txt</c> beside the csproj.</summary>
    protected abstract string SnapshotPath { get; }

    /// <summary>Shims registered by the module for members it removed.</summary>
    protected virtual ShimRegistry Shims => new();

    /// <summary>The surface as it is in this build.</summary>
    protected ApiSnapshot Current => ApiSurfaceReader.Read(ModuleAssembly, ApiVersion);

    [Fact]
    public void SurfaceSnapshotRoundTripsThroughItsTextForm()
    {
        var parsed = ApiSnapshot.Parse(Current.Render());

        Assert.Equal(Current.Render(), parsed.Render());
    }

    [Fact]
    public void CommittedSnapshotMatchesTheLiveSurface()
    {
        if (Environment.GetEnvironmentVariable("BAZAAR_UPDATE_API") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SnapshotPath)!);
            File.WriteAllText(SnapshotPath, Current.Render());
            return;
        }

        Assert.True(File.Exists(SnapshotPath), $"Missing snapshot {SnapshotPath}. Run with BAZAAR_UPDATE_API=1 to create it.");
        Assert.Equal(File.ReadAllText(SnapshotPath), Current.Render());
    }

    [Fact]
    public void VersionBumpMatchesSurfaceChange()
    {
        if (!File.Exists(SnapshotPath))
        {
            return;
        }

        var problems = SemVerGate.Check(ApiSnapshot.Parse(File.ReadAllText(SnapshotPath)), Current);

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void ShimsResolveToMembersThatExist()
    {
        var problems = Shims.Validate(Current);

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}
