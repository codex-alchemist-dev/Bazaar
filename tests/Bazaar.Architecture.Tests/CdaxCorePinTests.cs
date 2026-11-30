namespace Bazaar.Architecture.Tests;

/// <summary>
/// Pin guard: the manifest facts that Bazaar modules declare (Description, Tags, SingleOwnerSeams) only exist in Cdax.Core from
/// commit 4b9ca56. A stale submodule checkout that moves the pin back breaks every manifest at compile time, so fail here with the reason.
/// </summary>
public class CdaxCorePinTests
{
    internal static readonly string[] RequiredManifestMembers = ["string? Description", "IReadOnlyList<string>? Tags", "IReadOnlyList<string>? SingleOwnerSeams"];

    internal static IEnumerable<string> MissingMembers(string manifestSource) =>
        RequiredManifestMembers.Where(m => !manifestSource.Contains(m, StringComparison.Ordinal));

    [Fact]
    public void Pinned_cdax_core_manifest_has_description_tags_and_seams()
    {
        var path = RepoPaths.ExternalCdaxProjectFile("Cdax.Core").Replace("Cdax.Core.csproj", "ComponentManifest.cs");
        var missing = MissingMembers(File.ReadAllText(path)).ToArray();

        Assert.True(
            missing.Length == 0,
            "The external/Cdax.Core pin is older than 4b9ca56 (ComponentManifest lacks: " + string.Join(", ", missing)
            + "). Run `git submodule update --init` after merging main, then `git -C external/Cdax.Core checkout 4b9ca56` or newer and commit the pin.");
    }

    [Fact]
    public void Seeded_old_manifest_is_flagged()
    {
        Assert.Equal(RequiredManifestMembers, MissingMembers("public sealed record ComponentManifest(string Id);"));
        Assert.Empty(MissingMembers(string.Join(' ', RequiredManifestMembers)));
    }
}
