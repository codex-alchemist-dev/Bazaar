using Bazaar.Server.Modules.Health;

namespace Bazaar.Server.Reimport;

/// <summary>The module's health probes (doc 76 section 6.10). Liveness stays free of I/O; the resolver self-test is pure.</summary>
public static class ReimportHealth
{
    /// <summary>Runs every row of the section 6.2 matrix through the pure resolver and fails when any row differs.</summary>
    public static ModuleProbe ResolverSelfTest { get; } = ModuleProbe.Of("resolver-matrix", _ => MatrixHolds() ? ProbeOutcome.Ok : ProbeOutcome.Broken);

    /// <summary>True when the four rows of the matrix resolve as documented.</summary>
    public static bool MatrixHolds()
    {
        var baseline = new Dictionary<string, string?> { ["a"] = "1", ["b"] = "1", ["c"] = "1", ["d"] = "1" };
        var ours = new Dictionary<string, string?> { ["a"] = "9", ["b"] = "1", ["c"] = "2", ["d"] = "3" };
        var theirs = new Dictionary<string, string?> { ["a"] = "1", ["b"] = "2", ["c"] = "2", ["d"] = "4" };
        var r = ThreeWayResolver.ResolveFor("self", "test", baseline, ours, theirs);
        return r.Resolved["a"] == "9"
            && r.Resolved["b"] == "2" && r.AppliedFields.SequenceEqual(["b"])
            && r.Resolved["c"] == "2"
            && r.Resolved["d"] == "3" && r.Conflicts is [{ Field: "d" }];
    }
}
