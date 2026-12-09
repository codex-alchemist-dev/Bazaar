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
/// Base API-surface tests. The module supplies its current snapshot and, once a release exists, the previous one. The
/// tests check that the snapshot text round-trips and that the SemVer gate passes against the previous release.
/// </summary>
public abstract class ModuleApiSurfaceContractTests
{
    /// <summary>The snapshot of the surface as it is in this build.</summary>
    protected abstract ApiSnapshot Current { get; }

    /// <summary>The snapshot of the last released version, or null before the first release.</summary>
    protected virtual ApiSnapshot? Previous => null;

    /// <summary>Shims registered by the module for members it removed.</summary>
    protected virtual ShimRegistry Shims => new();

    [Fact]
    public void SurfaceSnapshotRoundTripsThroughItsTextForm()
    {
        var parsed = ApiSnapshot.Parse(Current.Render());

        Assert.Equal(Current.Render(), parsed.Render());
    }

    [Fact]
    public void VersionBumpMatchesSurfaceChange()
    {
        if (Previous is null)
        {
            return;
        }

        var problems = SemVerGate.Check(Previous, Current);

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void ShimsResolveToMembersThatExist()
    {
        var problems = Shims.Validate(Current);

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}
