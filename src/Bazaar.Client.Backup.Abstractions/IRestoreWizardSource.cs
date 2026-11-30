using Bazaar.Contracts.Restore;

namespace Bazaar.Client.Backup;

/// <summary>
/// Where the restore wizard screen gets its restore (doc 33 "Restore rules", doc 48 sections 6 and 7). A head implements it over the
/// authenticated server connection; nothing is cached on the device, and the passphrase is held only for the start call. Only the
/// owner may call it; the server refuses anyone else. Tests use a fake.
/// </summary>
public interface IRestoreWizardSource
{
    /// <summary>
    /// Starts a restore of the bundle named in the server's restore inbox. Answers at once with the first state; the restore runs on the
    /// server, so poll <see cref="GetStateAsync"/>. Throws <see cref="RestoreSourceException"/> when the server refuses.
    /// </summary>
    ValueTask<RestoreStatusDto> StartAsync(RestoreStartDto request, CancellationToken cancellationToken);

    /// <summary>Reads where a restore stands. Throws <see cref="RestoreSourceException"/> with code <c>restore_not_found</c> for an unknown id.</summary>
    ValueTask<RestoreStatusDto> GetStateAsync(string restoreId, CancellationToken cancellationToken);

    /// <summary>
    /// Sends the owner's confirmation that writes may be enabled, with the hardware-key and biometric assertions. Throws
    /// <see cref="RestoreSourceException"/> when the server refuses (wrong state, assertion refused, unavailable).
    /// </summary>
    ValueTask<RestoreStatusDto> ConfirmWritesAsync(string restoreId, RestoreConfirmWritesDto confirmation, CancellationToken cancellationToken);
}

/// <summary>A restore call the server refused or could not answer. <see cref="Code"/> is the server's fixed error code.</summary>
public sealed class RestoreSourceException : Exception
{
    /// <summary>Creates the exception for an HTTP status and a fixed code.</summary>
    public RestoreSourceException(int statusCode, string code)
        : base($"The restore call failed: {code} (HTTP {statusCode}).")
    {
        StatusCode = statusCode;
        Code = code;
    }

    /// <summary>The HTTP status the server answered with.</summary>
    public int StatusCode { get; }

    /// <summary>The server's fixed error code, such as <c>restore_in_progress</c> or <c>restore_unavailable</c>.</summary>
    public string Code { get; }
}
