using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.CodingReview.Sources;

/// <summary>
/// Limits on what the review sources read (doc 17, "Review context sources" [PROPOSED]). Keys under <c>Coding:Review:Sources</c>:
/// <c>MaxFiles</c> (default 200), <c>MaxPatchBytes</c> (default 400000, over all files) and <c>ThreadLines</c> (default 20). The review
/// context builder applies its own, smaller caps afterwards; these only bound what is fetched.
/// </summary>
public sealed record ReviewSourcesOptions(int MaxFiles = 200, int MaxPatchBytes = 400_000, int ThreadLines = 20)
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Coding:Review:Sources";

    /// <summary>Reads the options; a value that is not a positive whole number stops the host start with the key named.</summary>
    public static ReviewSourcesOptions From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var d = new ReviewSourcesOptions();
        return new ReviewSourcesOptions(
            Read(configuration, "MaxFiles", d.MaxFiles),
            Read(configuration, "MaxPatchBytes", d.MaxPatchBytes),
            Read(configuration, "ThreadLines", d.ThreadLines));
    }

    private static int Read(IConfiguration configuration, string name, int fallback)
    {
        var text = configuration[$"{Section}:{name}"];
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0
            ? v
            : throw new InvalidOperationException($"{Section}:{name} must be a positive whole number.");
    }
}
