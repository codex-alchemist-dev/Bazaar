using Bazaar.Server.VmImageBuild.Abstractions;
using Bazaar.Server.Vms.Abstractions;

namespace Bazaar.Server.VmImageBuild;

/// <summary>
/// The seam for the Windows (Hyper-V) half of the image build (docs/design/16 "Golden image build", PROPOSED). The Hyper-V builder is a later
/// wave on the owner's PC: it needs a Windows base VHDX, Hyper-V and the Windows guest agent. Until it registers, a Windows request is answered
/// with <see cref="GuestImageBuildOutcome.NotSupported"/> and nothing is attempted.
/// </summary>
public sealed class WindowsGuestImageBuilder : IGuestImageBuilder
{
    /// <inheritdoc />
    public VmGuestOs Os => VmGuestOs.Windows;

    /// <inheritdoc />
    public Task<GuestImageBuildResult> BuildAsync(GuestImageBuildRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new GuestImageBuildResult(GuestImageBuildOutcome.NotSupported, "The Windows (Hyper-V) golden image build is not built yet; it runs on the owner's PC in a later wave."));

    /// <inheritdoc />
    public Task<GuestImageBuildResult> VerifyAsync(string sealRecordPath, string expectedGuestAgentVersion, CancellationToken cancellationToken) =>
        Task.FromResult(new GuestImageBuildResult(GuestImageBuildOutcome.NotSupported, "The Windows (Hyper-V) golden image build is not built yet."));
}
