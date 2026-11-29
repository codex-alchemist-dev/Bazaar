namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// The KEK part of the host bootstrap values (doc 14, KEK ownership; doc 03). It is bound from the same <c>Bazaar:Host</c> section as the
/// core host options and owned here, so core carries no KEK setting. Everything else lives in the settings registry or behind a secret reference.
/// </summary>
public sealed class KekHostOptions
{
    /// <summary>Configuration section, bound from <c>BAZAAR__HOST__*</c> environment variables.</summary>
    public const string SectionName = "Bazaar:Host";

    /// <summary>Optional secret reference for the key-encryption key. Null until Windows KEK custody is decided (doc 03, conflict 3).</summary>
    public string? KekReference { get; set; }
}
