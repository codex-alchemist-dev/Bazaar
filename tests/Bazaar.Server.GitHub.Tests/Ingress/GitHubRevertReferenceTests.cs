using Bazaar.Server.GitHub.Ingress;

namespace Bazaar.Server.GitHub.Tests.Ingress;

/// <summary>Which PR a revert PR reverts (doc 21, merged-PR facts).</summary>
public sealed class GitHubRevertReferenceTests
{
    private const string _repo = "codex-alchemist-dev/Bazaar";

    [Theory]
    [InlineData("Revert \"Add the thing\"", "Reverts codex-alchemist-dev/Bazaar#12", 12)]
    [InlineData("Revert \"Add the thing\"", "Reverts #12", 12)]
    [InlineData("Revert \"Add the thing\"", "Reverts CODEX-alchemist-dev/bazaar#7\n\nSome more text.", 7)]
    [InlineData("Revert \"Add the thing\"", "Because it broke.\n\nReverts #3.", 3)]
    [InlineData("Revert \"Add the thing\"", "Reverts other/repo#5 and reverts #6", 6)]
    public void A_same_repo_revert_names_the_original(string title, string body, int expected) =>
        Assert.Equal(expected, GitHubRevertReference.Parse(_repo, title, body));

    [Theory]
    [InlineData("Revert \"Add the thing\"", "Reverts other/repo#12")]
    [InlineData("Revert \"Add the thing\"", "Nothing to see here")]
    [InlineData("Revert \"Add the thing\"", "Reverts #0")]
    [InlineData("Revert \"Add the thing\"", "Reverts #99999999999")]
    [InlineData("Revert Add the thing", "Reverts #12")]
    [InlineData("revert \"Add the thing\"", "Reverts #12")]
    [InlineData("Add the thing", "Reverts #12")]
    [InlineData("Revert \"Add the thing\"", null)]
    [InlineData(null, "Reverts #12")]
    public void Anything_else_is_not_a_revert(string? title, string? body) =>
        Assert.Null(GitHubRevertReference.Parse(_repo, title, body));
}
