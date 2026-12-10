using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Hosting;

/// <summary>Checks host options at start. Each failure names the configuration key so the startup error is actionable.</summary>
public sealed class BazaarHostOptionsValidator(bool managedDatabase = false) : IValidateOptions<BazaarHostOptions>
{
    /// <summary>Configuration key of the database mode (owned by the managed PostgreSQL component).</summary>
    public const string DatabaseModeKey = "Bazaar:Database:Mode";

    /// <summary>Whether the configuration asks for the managed database, where the connection comes from the bootstrapped cluster (doc 42 section 6.8).</summary>
    public static bool IsManagedDatabase(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return string.Equals(configuration[DatabaseModeKey]?.Trim(), "Managed", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The validator for the mode this configuration asks for.</summary>
    public static BazaarHostOptionsValidator For(IConfiguration configuration) => new(IsManagedDatabase(configuration));

    public ValidateOptionsResult Validate(string? name, BazaarHostOptions options)
    {
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.DataRoot))
        {
            failures.Add($"{BazaarHostOptions.SectionName}:DataRoot is required.");
        }
        else if (!Path.IsPathFullyQualified(options.DataRoot))
        {
            failures.Add($"{BazaarHostOptions.SectionName}:DataRoot must be an absolute path.");
        }

        // Doc 42 section 6.8: External mode needs the reference; Managed mode derives the connection from its cluster and must not also be given one.
        if (managedDatabase)
        {
            if (!string.IsNullOrWhiteSpace(options.DatabaseConnectionReference))
            {
                failures.Add($"{BazaarHostOptions.SectionName}:DatabaseConnectionReference must be blank when {DatabaseModeKey} is Managed; the connection comes from the managed cluster.");
            }
        }
        else if (string.IsNullOrWhiteSpace(options.DatabaseConnectionReference))
        {
            failures.Add($"{BazaarHostOptions.SectionName}:DatabaseConnectionReference is required; use a secret reference such as env:NAME.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
