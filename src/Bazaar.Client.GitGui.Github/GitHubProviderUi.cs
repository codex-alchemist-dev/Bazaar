namespace Bazaar.Client.GitGui.Github;

/// <summary>
/// The GitHub presentation of a PR: wording, state labels and site links (doc 52, Client). It never calls GitHub and
/// never holds a credential.
/// </summary>
public sealed class GitHubProviderUi : IGitProviderUi
{
    private readonly string _webBase;

    /// <summary>Builds the UI for github.com, or for an Enterprise Server when <paramref name="options"/> sets one.</summary>
    /// <exception cref="ArgumentException">The web address is not an absolute http or https address.</exception>
    public GitHubProviderUi(GitHubProviderUiOptions? options = null)
    {
        _webBase = GitHubLinkRules.NormaliseWebBase((options ?? new GitHubProviderUiOptions()).WebBase);
    }

    /// <inheritdoc />
    public string ProviderId => "github";

    /// <inheritdoc />
    public string DisplayName => "GitHub";

    /// <inheritdoc />
    public string PrNoun => "pull request";

    /// <inheritdoc />
    public string CheckLabel(string state) => state switch
    {
        "pending" => "Pending",
        "success" => "Passed",
        "failure" => "Failed",
        "skipped" => "Skipped",
        _ => state,
    };

    /// <inheritdoc />
    public string ReviewLabel(string verdict) => verdict switch
    {
        "comment" => "Commented",
        "requestchanges" => "Changes requested",
        "approve" => "Approved",
        _ => verdict,
    };

    /// <inheritdoc />
    public Uri? PrWebUrl(string repoFullName, long number) => GitHubLinkRules.PrPage(_webBase, repoFullName, number);

    /// <inheritdoc />
    public Uri? CommitWebUrl(string repoFullName, string sha) => GitHubLinkRules.CommitPage(_webBase, repoFullName, sha);
}
