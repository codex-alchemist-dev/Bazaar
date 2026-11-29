namespace Bazaar.Server.Components.Backup.Offsite;

/// <summary>
/// Resolves <c>backup.offsite_credentials_ref</c> to the text it names. The host maps this to its secret resolution
/// (doc 14); the backup project never reads a secret from plain configuration. Implementations throw when the
/// reference cannot be resolved, with an error that names the reference and never a value.
/// </summary>
public interface IOffsiteCredentialSource
{
    Task<string> ReadAsync(string reference, CancellationToken ct);
}
