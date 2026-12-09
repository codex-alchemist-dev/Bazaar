namespace Bazaar.Release.Sbom;

/// <summary>
/// The promotion gate (doc 49 section 3, with section 6 rings): a build whose stored SBOM shows a known vulnerability at or above the
/// blocking severity, or a denied licence, does not leave its ring. Nothing is cleared by silence: no SBOM or an unreachable advisory
/// feed holds the build too. The gate only reads; it halts nothing and records nothing.
/// </summary>
public sealed class ReleasePromotionGate(ISignedSbomStore store, ISbomValidator validator, ISbomScanner scanner, SbomOptions options) : IReleasePromotionGate
{
    /// <inheritdoc />
    public async ValueTask<PromotionVerdict> CheckAsync(string version, string ring, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        var signed = await store.GetAsync(version, cancellationToken).ConfigureAwait(false);
        if (signed is null)
        {
            return options.RequireSbom ? new PromotionVerdict(false, "no_sbom", []) : new PromotionVerdict(true, "no_gate_needed", []);
        }

        var check = validator.Validate(signed.SbomJson);
        if (!check.Valid)
        {
            return new PromotionVerdict(false, "no_sbom", []);
        }

        SbomScanResult scan;
        try
        {
            scan = await scanner.ScanAsync(check.Components, cancellationToken).ConfigureAwait(false);
        }
        catch (SbomException)
        {
            return new PromotionVerdict(false, "scan_unavailable", []);
        }

        var blocking = scan.Advisories.Where(a => a.Severity >= options.BlockAtOrAbove).Select(a => a.Id).ToArray();
        if (blocking.Length > 0)
        {
            return new PromotionVerdict(false, "critical_vulnerability", blocking);
        }

        var licences = scan.LicenceFindings
            .Where(l => l.Reason == "denied" || (options.BlockUndeclaredLicence && l.Reason == "undeclared"))
            .Select(l => l.Component).ToArray();
        return licences.Length > 0 ? new PromotionVerdict(false, "licence_denied", licences) : new PromotionVerdict(true, "clean", []);
    }
}
