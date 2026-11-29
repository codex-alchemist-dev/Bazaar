namespace Bazaar.Server.Components.Backup.Offsite;

/// <summary>Fail-closed default: no secret resolution exists, so a configured reference cannot be used.</summary>
public sealed class UnavailableOffsiteCredentialSource : IOffsiteCredentialSource
{
    public Task<string> ReadAsync(string reference, CancellationToken ct) =>
        throw new InvalidOperationException("No secret resolver is available for the offsite credentials reference.");
}
