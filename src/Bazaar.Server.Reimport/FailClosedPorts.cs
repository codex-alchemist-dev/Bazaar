using Cdax.Core;

namespace Bazaar.Server.Reimport;

/// <summary>
/// The default token verifier: it rejects every token. The signing key lives in the Identity Service (doc 76 section 6.3), and this module
/// holds no key code, so until a host binds a real verifier no re-import can pass and nothing is written (fail closed).
/// </summary>
public sealed class FailClosedSnapshotTokenVerifier : ISnapshotTokenVerifier
{
    /// <inheritdoc />
    public ValueTask<TokenVerification> VerifyAsync(string token, DateTimeOffset now, CancellationToken ct) =>
        ValueTask.FromResult(TokenVerification.Rejected("No round-trip token verifier is bound on this install. Ask the operator to enable the Identity Service signing key, then re-export."));
}

/// <summary>The default content scanner: it refuses every source until the portability sandbox and secret scanner are bound (doc 76 section 6.6).</summary>
public sealed class FailClosedContentScanner : IReimportContentScanner
{
    /// <inheritdoc />
    public ValueTask<ScanVerdict> ScanAsync(ReimportSubmission submission, CancellationToken ct) =>
        ValueTask.FromResult(new ScanVerdict(false, "No content scanner is bound on this install."));
}

/// <summary>The default delegation policy: nobody may decide on behalf of another member until the owner binds a role check.</summary>
public sealed class FailClosedOnBehalfOfAuthorizer : IOnBehalfOfAuthorizer
{
    /// <inheritdoc />
    public ValueTask<bool> MayActForAsync(Principal decidedBy, Principal onBehalfOf, CancellationToken ct) => ValueTask.FromResult(false);
}
