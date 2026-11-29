namespace Module.Portability;

/// <summary>
/// Argon2id cost parameters for a passphrase-derived key. They are written into every archive header, so an archive
/// stays readable when the defaults change. The KDF itself is a provider and is not part of this library.
/// </summary>
/// <param name="MemoryKiB">Memory cost in KiB.</param>
/// <param name="TimeCost">Number of passes over memory.</param>
/// <param name="Parallelism">Lanes (degree of parallelism).</param>
public readonly record struct Argon2Parameters(int MemoryKiB, int TimeCost, int Parallelism)
{
    /// <summary>RFC 9106 second recommended profile: 64 MiB, three passes, four lanes.</summary>
    public static Argon2Parameters Default { get; } = new(65_536, 3, 4);
}
