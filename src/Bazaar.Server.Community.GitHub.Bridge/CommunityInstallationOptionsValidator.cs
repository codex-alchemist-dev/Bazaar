using Microsoft.Extensions.Options;

namespace Bazaar.Server.Community.GitHub.Bridge;

public sealed class CommunityInstallationOptionsValidator : IValidateOptions<CommunityInstallationOptions>
{
    public ValidateOptionsResult Validate(string? name, CommunityInstallationOptions options)
    {
        var errors = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < options.Entries.Count; i++)
        {
            var e = options.Entries[i];
            var at = $"{CommunityInstallationOptions.SectionName}:Entries:{i}";
            if (string.IsNullOrWhiteSpace(e.Owner) || e.Owner == "*" || e.Owner.Contains('/', StringComparison.Ordinal))
            {
                errors.Add($"{at}: owner must be a concrete owner name.");
            }

            if (string.IsNullOrWhiteSpace(e.Repo) || e.Repo.Contains('/', StringComparison.Ordinal))
            {
                errors.Add($"{at}: repo must be a repository name or '*'.");
            }

            if (e.InstallationId <= 0)
            {
                errors.Add($"{at}: installationId must be positive.");
            }

            if (e.RepositoryId <= 0)
            {
                errors.Add($"{at}: repositoryId must be positive.");
            }

            if (!seen.Add($"{e.Owner}/{e.Repo}"))
            {
                errors.Add($"{at}: duplicate entry for {e.Owner}/{e.Repo}.");
            }
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
