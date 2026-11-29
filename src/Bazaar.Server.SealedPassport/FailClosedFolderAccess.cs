namespace Bazaar.Server.SealedPassport;

/// <summary>The default when no <see cref="ISealedProfileFolderAccess"/> provider is registered: the root check always reports a problem, so no plaintext folder is ever made.</summary>
internal sealed class FailClosedFolderAccess : ISealedProfileFolderAccess
{
    public const string Problem = "No sealed profile folder provider (Windows or Linux) is registered, so the mount root cannot be checked; plaintext profile folders are refused.";

    public static FailClosedFolderAccess Instance { get; } = new();

    public void CreateOwnerOnly(string path) => throw new InvalidOperationException(Problem);

    public string? CheckRoot(string root) => Problem;
}
