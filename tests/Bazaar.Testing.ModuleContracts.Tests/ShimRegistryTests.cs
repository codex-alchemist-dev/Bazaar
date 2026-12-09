using Bazaar.Testing.ModuleContracts;

namespace Bazaar.Testing.ModuleContracts.Tests;

public sealed class ShimRegistryTests
{
    private static readonly ApiSnapshot V2 = new(
        new ModuleApiVersion(2, 0, 0),
        [new ApiMember("M:A.NewName")]);

    private static ShimRegistry Registry()
    {
        var registry = new ShimRegistry();
        registry.Register(new ShimEntry("M:A.OldName", "M:A.NewName", ProvidedInMajor: 2, RemovedInMajor: 3));
        return registry;
    }

    [Fact]
    public void Shim_keeps_the_old_member_working_during_its_major_cycle()
    {
        var registry = Registry();

        Assert.Equal("M:A.NewName", registry.Resolve("M:A.OldName", apiMajor: 2));
    }

    [Fact]
    public void Shim_stops_resolving_once_its_removal_major_is_reached()
    {
        Assert.Null(Registry().Resolve("M:A.OldName", apiMajor: 3));
    }

    [Fact]
    public void Unknown_member_does_not_resolve()
    {
        Assert.Null(Registry().Resolve("M:A.Other", apiMajor: 2));
    }

    [Fact]
    public void Validate_passes_when_replacement_exists_and_shim_is_live()
    {
        Assert.Empty(Registry().Validate(V2));
    }

    [Fact]
    public void Validate_fails_when_the_replacement_is_missing()
    {
        var registry = new ShimRegistry();
        registry.Register(new ShimEntry("M:A.OldName", "M:A.Missing", ProvidedInMajor: 2, RemovedInMajor: 3));

        var problems = registry.Validate(V2);

        Assert.Contains(problems, p => p.Contains("M:A.Missing", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_fails_when_a_shim_outlives_its_removal_major()
    {
        var registry = new ShimRegistry();
        registry.Register(new ShimEntry("M:A.OldName", "M:A.NewName", ProvidedInMajor: 1, RemovedInMajor: 2));

        var problems = registry.Validate(V2);

        Assert.Contains(problems, p => p.Contains("should have been removed", StringComparison.Ordinal));
    }

    [Fact]
    public void Register_rejects_removal_not_after_provision()
    {
        var registry = new ShimRegistry();

        Assert.Throws<ArgumentException>(() =>
            registry.Register(new ShimEntry("M:A.OldName", "M:A.NewName", ProvidedInMajor: 2, RemovedInMajor: 2)));
    }
}
