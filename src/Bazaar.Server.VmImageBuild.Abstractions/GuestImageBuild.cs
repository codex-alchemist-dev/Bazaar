using Bazaar.Server.Vms.Abstractions;

namespace Bazaar.Server.VmImageBuild.Abstractions;

/// <summary>
/// What to build: a golden (parent) image for one guest OS with the guest agent baked in (docs/design/16 "Golden image and rebase").
/// Every path is absolute and on the machine that runs the builder.
/// </summary>
/// <param name="Os">The guest OS. A builder serves exactly one OS.</param>
/// <param name="Version">The recipe version N of the image (greater than zero).</param>
/// <param name="BaseImagePath">The operator-supplied base disk (for Linux a cloud image in qcow2 or raw form). It is never modified.</param>
/// <param name="BaseImageSha256">The SHA-256 the operator pins for the base disk (64 hex digits). A mismatch stops the build.</param>
/// <param name="GuestAgentPath">The published, self-contained guest agent binary for the guest's architecture.</param>
/// <param name="GuestAgentVersion">The agent's version as the agent reports it in its Hello (for example <c>0.1.1</c>).</param>
/// <param name="OutputDirectory">The directory that receives the sealed image and its seal record (the KVM <c>ImageDirectory</c>).</param>
/// <param name="ImageId">The image version id that names the file (<c>&lt;32 hex digits&gt;.qcow2</c>); a new id is made when this is null.</param>
/// <param name="Packages">Extra distribution packages to install in the image. Empty by default; the base image must already carry the QEMU guest agent.</param>
/// <param name="AgentRoots">The directories the guest agent may read and write; null means the defaults for the guest OS.</param>
/// <param name="ToolArchives">Pinned tool archives to install (<c>ripgrep</c>, <c>dotnet</c>); each is hash-checked on the host before the build and again in the image. Null or empty installs none.</param>
public sealed record GuestImageBuildRequest(
    VmGuestOs Os,
    int Version,
    string BaseImagePath,
    string BaseImageSha256,
    string GuestAgentPath,
    string GuestAgentVersion,
    string OutputDirectory,
    Guid? ImageId = null,
    IReadOnlyList<string>? Packages = null,
    IReadOnlyList<string>? AgentRoots = null,
    IReadOnlyList<GuestImageToolArchive>? ToolArchives = null);

/// <summary>
/// A tool archive baked into the image: <c>ripgrep</c> (the <c>rg</c> search the coding harness uses) or <c>dotnet</c> (the .NET SDK the default
/// run_checks needs). The archive is a <c>.tar.gz</c> the operator already holds; nothing is fetched inside the image.
/// </summary>
/// <param name="Name">Which tool: <c>ripgrep</c> or <c>dotnet</c>.</param>
/// <param name="Version">The exact version the archive holds; the image build checks the installed program reports it.</param>
/// <param name="ArchivePath">Absolute path of the <c>.tar.gz</c>.</param>
/// <param name="Sha256">The SHA-256 the operator pins for the archive (64 hex digits).</param>
public sealed record GuestImageToolArchive(string Name, string Version, string ArchivePath, string Sha256);

/// <summary>How a build or a verification ended. Only <see cref="Built"/> and <see cref="Verified"/> mean the image is usable.</summary>
public enum GuestImageBuildOutcome
{
    /// <summary>The image was built, sealed and verified.</summary>
    Built,
    /// <summary>A sealed image passed verification.</summary>
    Verified,
    /// <summary>The request or an existing file made the build impossible.</summary>
    InvalidRequest,
    /// <summary>No builder serves this OS yet.</summary>
    NotSupported,
    /// <summary>The base image file does not exist.</summary>
    BaseImageMissing,
    /// <summary>The base image does not match the pinned hash.</summary>
    BaseImageHashMismatch,
    /// <summary>The guest agent binary does not exist.</summary>
    GuestAgentMissing,

    /// <summary>A tool archive does not exist.</summary>
    ToolArchiveMissing,

    /// <summary>A tool archive does not match its pinned hash.</summary>
    ToolArchiveHashMismatch,
    /// <summary>A required program is not installed.</summary>
    ToolMissing,
    /// <summary>A required program failed or timed out.</summary>
    ToolFailed,
    /// <summary>The image was built but could not be sealed.</summary>
    SealFailed,
    /// <summary>The image or its record failed verification.</summary>
    VerificationFailed,
}

/// <summary>The result of a build or a verification. <see cref="Message"/> never carries a secret.</summary>
public sealed record GuestImageBuildResult(
    GuestImageBuildOutcome Outcome,
    string Message,
    string? ImagePath = null,
    string? Sha256 = null,
    string? SealRecordPath = null,
    Guid? ImageId = null)
{
    /// <summary>True for a built or verified image.</summary>
    public bool IsSuccess => Outcome is GuestImageBuildOutcome.Built or GuestImageBuildOutcome.Verified;
}

/// <summary>
/// Builds and verifies golden images for one guest OS. The Linux/KVM builder is the first; the Hyper-V builder is a later wave on the
/// owner's PC and registers as a second implementation. A builder starts no process until a call reaches it.
/// </summary>
public interface IGuestImageBuilder
{
    /// <summary>The guest OS this builder serves.</summary>
    VmGuestOs Os { get; }

    /// <summary>Builds, seals and verifies one image. Failures are returned, not thrown; cancellation propagates.</summary>
    Task<GuestImageBuildResult> BuildAsync(GuestImageBuildRequest request, CancellationToken cancellationToken);

    /// <summary>Verifies a sealed image from its seal record: file present, hash, read-only and guest agent version.</summary>
    Task<GuestImageBuildResult> VerifyAsync(string sealRecordPath, string expectedGuestAgentVersion, CancellationToken cancellationToken);
}
