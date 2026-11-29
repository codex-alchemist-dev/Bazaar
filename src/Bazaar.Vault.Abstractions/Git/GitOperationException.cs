namespace Bazaar.Server.Vault.Git;

/// <summary>
/// A git engine operation failed. Every <see cref="IGitProvider"/> and <see cref="IGitBranchWriter"/> implementation raises this
/// for engine failures, so callers catch one neutral type and never name the engine's exception (for example LibGit2Sharp's).
/// Argument and state errors that the contract documents (such as a missing commit-ish) keep their own types.
/// </summary>
public sealed class GitOperationException : Exception
{
    public GitOperationException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
