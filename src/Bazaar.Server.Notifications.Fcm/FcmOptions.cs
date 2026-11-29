namespace Bazaar.Server.Notifications.Fcm;

/// <summary>
/// The operator settings of the Firebase Cloud Messaging wake channel (HTTP v1). The service-account file is operator-supplied;
/// no credential is part of the code, the tests or the repository.
/// </summary>
/// <param name="ProjectId">The Firebase project id that owns the sender. Setting <c>Bazaar:Push:Fcm:ProjectId</c>.</param>
/// <param name="ServiceAccountFile">The path to the service-account JSON file. Setting <c>Bazaar:Push:Fcm:ServiceAccountFile</c>.</param>
public sealed record FcmOptions(string? ProjectId, string? ServiceAccountFile)
{
    /// <summary>The configuration key of <see cref="ProjectId"/>.</summary>
    public const string ProjectIdSetting = "Bazaar:Push:Fcm:ProjectId";

    /// <summary>The configuration key of <see cref="ServiceAccountFile"/>.</summary>
    public const string ServiceAccountFileSetting = "Bazaar:Push:Fcm:ServiceAccountFile";

    /// <summary>
    /// Checks the settings at startup, so a missing credential fails before the first wake is attempted.
    /// </summary>
    /// <param name="options">The settings to check.</param>
    /// <exception cref="InvalidOperationException">A setting is blank, or the service-account file does not exist.</exception>
    public static void Validate(FcmOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(options.ProjectId))
        {
            throw new InvalidOperationException(
                $"FCM is enabled but no project id is set (setting {ProjectIdSetting}).");
        }

        if (string.IsNullOrWhiteSpace(options.ServiceAccountFile))
        {
            throw new InvalidOperationException(
                $"FCM is enabled but no service-account file is set (setting {ServiceAccountFileSetting}).");
        }

        if (!File.Exists(options.ServiceAccountFile))
        {
            throw new InvalidOperationException(
                $"FCM is enabled but the service-account file does not exist: {options.ServiceAccountFile} (setting {ServiceAccountFileSetting}).");
        }

        // The file holds a private key. On POSIX hosts it must not be readable or writable by group or others. Windows ACLs are
        // not checked here; the operator keeps the file in the data folder with its default owner-only permissions.
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode groupOrOther = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            if ((File.GetUnixFileMode(options.ServiceAccountFile) & groupOrOther) != 0)
            {
                throw new InvalidOperationException(
                    $"The FCM service-account file must be readable only by its owner. Run chmod 600 on it (setting {ServiceAccountFileSetting}).");
            }
        }
    }
}
