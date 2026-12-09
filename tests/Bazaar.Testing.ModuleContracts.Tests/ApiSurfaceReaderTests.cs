using System.Reflection;
using Bazaar.Testing.ModuleContracts;

namespace Bazaar.Testing.ModuleContracts.Tests;

public sealed class ApiSurfaceReaderTests
{
    [Fact]
    public void Reads_public_types_and_members_of_the_kit_itself()
    {
        var snapshot = ApiSurfaceReader.Read(typeof(ApiSnapshot).Assembly, new ModuleApiVersion(0, 1, 0));

        Assert.Contains(snapshot.Members, m => m.Signature == "T:Bazaar.Testing.ModuleContracts.ApiSnapshot");
        Assert.Contains(snapshot.Members, m => m.Signature.StartsWith("M:Bazaar.Testing.ModuleContracts.SemVerGate.Check(", StringComparison.Ordinal));
    }

    [Fact]
    public void Reading_twice_gives_identical_text()
    {
        var assembly = typeof(ApiSnapshot).Assembly;
        var version = new ModuleApiVersion(0, 1, 0);

        Assert.Equal(ApiSurfaceReader.Read(assembly, version).Render(), ApiSurfaceReader.Read(assembly, version).Render());
    }

    [Fact]
    public void Compiler_generated_members_are_excluded()
    {
        var snapshot = ApiSurfaceReader.Read(typeof(ApiSnapshot).Assembly, new ModuleApiVersion(0, 1, 0));

        Assert.DoesNotContain(snapshot.Members, m => m.Signature.Contains('<', StringComparison.Ordinal));
    }
}
