namespace Bazaar.Server.Identity.Kek;

/// <summary>Inputs every KEK provider receives when it opens. Values come from host configuration; providers do not read the environment.</summary>
/// <param name="KeyRoot">The folder that holds the KEK file (the boot root or the data root).</param>
/// <param name="KeyPath">The full path of the key file for this provider kind.</param>
/// <param name="CreateIfMissing">True when a missing key may be created (setup and the restore wizard only).</param>
/// <param name="TpmPcrs">The PCR list that binds a <c>tpm</c> KEK (for example <c>7</c>). Ignored by other providers.</param>
public sealed record KekOptions(string KeyRoot, string KeyPath, bool CreateIfMissing, string? TpmPcrs = null);
