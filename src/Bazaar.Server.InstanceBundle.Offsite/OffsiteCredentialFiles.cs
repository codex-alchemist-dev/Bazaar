using Bazaar.Server.Components.Backup.Offsite;

namespace Bazaar.Server.InstanceBundle.Offsite;

/// <summary>
/// Reads the offsite credentials reference for the <c>offsite</c> command, which runs before the service graph and so has no secret resolver.
/// Only the bootstrap families the offsite composition names are served: <c>file:&lt;absolute path&gt;</c> and <c>env:&lt;NAME&gt;</c>. The text is
/// <c>NAME=value</c> lines, parsed by the restic provider; it never reaches an argument or the output.
/// </summary>
internal sealed class OffsiteCredentialFiles : IOffsiteCredentialSource
{
    public async Task<string> ReadAsync(string reference, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (reference.StartsWith("file:", StringComparison.Ordinal))
        {
            var path = reference["file:".Length..];
            if (!Path.IsPathFullyQualified(path))
                throw new InstanceOffsiteException("the credentials file must be an absolute path.");
            if (!File.Exists(path))
                throw new InstanceOffsiteException("the credentials file does not exist.");
            return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        }

        if (reference.StartsWith("env:", StringComparison.Ordinal))
        {
            return Environment.GetEnvironmentVariable(reference["env:".Length..])
                ?? throw new InstanceOffsiteException("the credentials environment variable is not set.");
        }

        throw new InstanceOffsiteException("the credentials reference must start with file: or env: (a secret:// reference needs the running host).");
    }
}

/// <summary>A refusal with one safe line for the operator.</summary>
internal sealed class InstanceOffsiteException(string message) : Exception(message);
