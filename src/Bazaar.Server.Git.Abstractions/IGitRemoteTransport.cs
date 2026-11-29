namespace Bazaar.Server.Git;

/// <summary>
/// Fetch and push against a repo's remote (doc 52, ported from the retired Git engine). A provider composes an implementation
/// and delegates <see cref="IGitProvider.FetchAsync"/> and <see cref="IGitProvider.PushAsync"/> to it, so the git engine
/// does not reference the transport's SDK. Implementations lease credentials per call and never log them.
/// </summary>
public interface IGitRemoteTransport
{
    Task FetchAsync(string repoPath, CancellationToken cancellationToken);

    Task PushAsync(string checkoutPath, string branch, CancellationToken cancellationToken);
}
