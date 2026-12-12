using System.Runtime.Versioning;
using Bazaar.Client.DeviceApproval;
using Bazaar.DeviceApproval;
using Bazaar.DeviceApproval.Windows;

namespace Bazaar.Client.Windows;

/// <summary>The TPM key and Windows Hello (doc 32 section 5a.1), behind <see cref="IDeviceApprovalPlatform"/>.</summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class WindowsDeviceApprovalPlatform : IDeviceApprovalPlatform
{
    /// <inheritdoc />
    public IPresenceVerifier Presence { get; } = new WindowsHelloPresence();

    /// <summary>The platform on Windows 10 2004 or newer; null anywhere else, so the head builds and runs on any OS.</summary>
    public static IDeviceApprovalPlatform? TryCreate() =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) ? new WindowsDeviceApprovalPlatform() : null;

    /// <inheritdoc />
    public bool HasEnrolledKey(string keyName) => TpmApprovalSigner.KeyExists(keyName);

    /// <inheritdoc />
    public IApprovalSigner OpenSigner(string keyName) => new TpmApprovalSigner(keyName);
}
