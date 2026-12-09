namespace Bazaar.UpdateFeed;

/// <summary>Where the feed lives on disk: one manifest per client OS and the archives it names (doc 37 section 4e).</summary>
public sealed class UpdateFeedLayout(string root)
{
    /// <summary>The feed folder.</summary>
    public string Root { get; } = Path.GetFullPath(root);

    /// <summary>The folder holding the archives, their digests and signatures.</summary>
    public string FilesDirectory => Path.Combine(Root, "files");

    /// <summary>The folder holding each release's SBOM and its signed attestation (doc 49 section 3).</summary>
    public string SbomDirectory => Path.Combine(Root, "sbom");

    /// <summary>The manifest file for one OS (<c>linux</c> or <c>windows</c>).</summary>
    public string ManifestPath(string os) => Path.Combine(Root, $"manifest-{os}.json");

    /// <summary>True for a name the feed may serve: letters, digits, dot, dash and underscore, no <c>..</c>.</summary>
    public static bool IsSafeFileName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 200 && !name.Contains("..", StringComparison.Ordinal)
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
}
