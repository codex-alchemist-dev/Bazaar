namespace Bazaar.Client.GitGui.Github;

/// <summary>
/// Options for the GitHub provider UI. The default targets github.com; a GitHub Enterprise Server instance sets its own web address
/// (doc 21 <c>github.web_base_address</c>, the same value as the server's <c>Bazaar:GitHub:WebBaseAddress</c>). The head passes the
/// value the server reports; the client has no other source for it.
/// </summary>
public sealed record GitHubProviderUiOptions
{
    /// <summary>The http or https web origin of the GitHub instance, optionally with a path prefix. No query or fragment.</summary>
    public string WebBase { get; init; } = "https://github.com";
}
