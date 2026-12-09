namespace Bazaar.Testing.ModuleContracts;

/// <summary>
/// A compatibility shim: an old member still answers, forwarding to its replacement, for the majors in
/// [<see cref="ProvidedInMajor"/>, <see cref="RemovedInMajor"/>). Doc 49 section 8: a previous major is served by shims
/// for one major cycle by default, and a shim is removed only in the release that removes the old major.
/// </summary>
public sealed record ShimEntry(string OldSignature, string ReplacementSignature, int ProvidedInMajor, int RemovedInMajor);

/// <summary>The shim registry for one module. Pure.</summary>
public sealed class ShimRegistry
{
    private readonly List<ShimEntry> _shims = [];

    public IReadOnlyList<ShimEntry> Shims => _shims;

    /// <summary>Registers a shim. Rejects a shim whose removal is not after its provision, or a duplicate old member.</summary>
    public void Register(ShimEntry shim)
    {
        ArgumentNullException.ThrowIfNull(shim);
        if (string.IsNullOrWhiteSpace(shim.OldSignature) || string.IsNullOrWhiteSpace(shim.ReplacementSignature))
        {
            throw new ArgumentException("Shim needs an old and a replacement signature.", nameof(shim));
        }

        if (shim.RemovedInMajor <= shim.ProvidedInMajor)
        {
            throw new ArgumentException("A shim is removed in a major after the one that provides it.", nameof(shim));
        }

        if (_shims.Any(s => string.Equals(s.OldSignature, shim.OldSignature, StringComparison.Ordinal)))
        {
            throw new ArgumentException($"A shim for '{shim.OldSignature}' is already registered.", nameof(shim));
        }

        _shims.Add(shim);
    }

    /// <summary>Returns the replacement signature when the old member is shimmed at <paramref name="apiMajor"/>, else null.</summary>
    public string? Resolve(string oldSignature, int apiMajor)
    {
        var shim = _shims.FirstOrDefault(s => string.Equals(s.OldSignature, oldSignature, StringComparison.Ordinal));
        return shim is not null && apiMajor >= shim.ProvidedInMajor && apiMajor < shim.RemovedInMajor
            ? shim.ReplacementSignature
            : null;
    }

    /// <summary>
    /// Checks the registry against the current snapshot: every replacement must exist in it, and no shim may outlive
    /// its removal major. Returns one problem per violation.
    /// </summary>
    public IReadOnlyList<string> Validate(ApiSnapshot current)
    {
        ArgumentNullException.ThrowIfNull(current);

        var problems = new List<string>();
        var live = current.Members.Select(m => m.Signature).ToHashSet(StringComparer.Ordinal);

        foreach (var shim in _shims)
        {
            if (!live.Contains(shim.ReplacementSignature))
            {
                problems.Add($"Shim for '{shim.OldSignature}' forwards to '{shim.ReplacementSignature}', which is not in {current.Version}.");
            }

            if (current.Version.Major >= shim.RemovedInMajor)
            {
                problems.Add($"Shim for '{shim.OldSignature}' should have been removed at major {shim.RemovedInMajor}; the current major is {current.Version.Major}.");
            }
        }

        return problems;
    }
}
