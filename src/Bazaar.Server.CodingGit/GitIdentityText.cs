namespace Bazaar.Server.CodingGit;

/// <summary>Plain-text checks for a commit author name and email. Used by the agent identity and by the model facts read from configuration.</summary>
public static class GitIdentityText
{
    public static bool IsSafeName(string name) =>
        name.Length > 0 && !name.Any(c => char.IsControl(c) || c is '<' or '>');

    public static bool IsSafeEmail(string email)
    {
        var value = email.Trim();
        var at = value.IndexOf('@', StringComparison.Ordinal);
        return at > 0
            && at == value.LastIndexOf('@')
            && at < value.Length - 1
            && !value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '<' or '>');
    }
}
