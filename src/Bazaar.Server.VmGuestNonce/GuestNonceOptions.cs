namespace Bazaar.Server.VmGuestNonce;

/// <summary>Limits of the guest nonce ledger (doc 16 "Guest nonce", PROPOSED). Constructor options with a shipped default.</summary>
public sealed class GuestNonceOptions
{
    /// <summary>The shortest lifetime an operator may set.</summary>
    public static readonly TimeSpan MinLifetime = TimeSpan.FromSeconds(30);

    /// <summary>The longest lifetime an operator may set.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromHours(1);

    private TimeSpan _lifetime = TimeSpan.FromMinutes(10);

    /// <summary>How long an issued nonce stays acceptable. Between <see cref="MinLifetime"/> and <see cref="MaxLifetime"/>; the default is 10 minutes.</summary>
    public TimeSpan Lifetime
    {
        get => _lifetime;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, MinLifetime);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxLifetime);
            _lifetime = value;
        }
    }
}
