using Bazaar.Client.DeviceApproval;
using Bazaar.DeviceApproval;
using Bazaar.DeviceApproval.Linux;

namespace Bazaar.Client.Linux.Approvals;

/// <summary>
/// The TPM 2.0 key and the confirm step (doc 32 section 5a.2) behind <see cref="IDeviceApprovalPlatform"/>. The key is only read here
/// (<see cref="HasEnrolledKey"/>); the head never creates one on its own, because enrolment (doc 32 section 5b) owns that.
/// </summary>
internal sealed class LinuxDeviceApprovalPlatform : IDeviceApprovalPlatform
{
    private readonly ITpmToolRunner _runner;
    private readonly TpmApprovalOptions _options;

    public LinuxDeviceApprovalPlatform(IApprovalConfirmation confirmation, TpmApprovalOptions options, ITpmToolRunner? runner = null)
    {
        ArgumentNullException.ThrowIfNull(confirmation);
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _runner = runner ?? new SystemTpmToolRunner(options);
        Presence = new ConfirmPresenceVerifier(confirmation);
    }

    /// <inheritdoc />
    public IPresenceVerifier Presence { get; }

    /// <summary>
    /// The platform on Linux; null anywhere else, so the head builds and runs on any OS. The handle and TCTI follow the client
    /// settings <c>BAZAAR_APPROVAL_TPM_HANDLE</c> and <c>TPM2TOOLS_TCTI</c>; a handle that is not eight hex digits is ignored with the default used.
    /// </summary>
    public static IDeviceApprovalPlatform? TryCreate(IApprovalConfirmation confirmation, Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var handle = environment("BAZAAR_APPROVAL_TPM_HANDLE");
        var options = new TpmApprovalOptions(Tcti: environment("TPM2TOOLS_TCTI"));
        if (TpmApprovalOptions.IsValidHandle(handle))
        {
            // A bad value keeps the shipped handle; it must never reach a tool argument.
            options = options with { Handle = handle! };
        }

        return new LinuxDeviceApprovalPlatform(confirmation, options);
    }

    /// <inheritdoc />
    public bool HasEnrolledKey(string keyName) => TpmApprovalSigner.KeyExists(_runner, _options);

    /// <inheritdoc />
    public IApprovalSigner OpenSigner(string keyName) => new TpmApprovalSigner(_runner, _options);
}
