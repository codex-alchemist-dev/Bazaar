using Microsoft.Extensions.Options;

namespace Bazaar.Server.Identity.Kek;

/// <summary>Checks the KEK host option at start. Each failure names the configuration key so the startup error is actionable.</summary>
public sealed class KekHostOptionsValidator : IValidateOptions<KekHostOptions>
{
    public ValidateOptionsResult Validate(string? name, KekHostOptions options)
    {
        var failures = new List<string>();

        if (options.KekReference is not null && string.IsNullOrWhiteSpace(options.KekReference))
        {
            failures.Add($"{KekHostOptions.SectionName}:KekReference must be omitted or non-empty.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
