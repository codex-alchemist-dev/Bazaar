using System.Security.Cryptography;
using Bazaar.Server.Components.Backup.Recovery;

namespace Bazaar.Server.Components.Backup.Tests.Recovery;

public sealed class ShamirSecretSharingTests
{
    private static byte[] Secret() => RandomNumberGenerator.GetBytes(32);

    [Theory]
    [InlineData(2, 3)]
    [InlineData(3, 5)]
    [InlineData(5, 5)]
    [InlineData(1, 1)]
    public void Any_k_shares_recover_the_secret(int k, int n)
    {
        var secret = Secret();
        var set = ShamirSecretSharing.Split(secret, k, n);

        Assert.Equal(n, set.Shares.Count);
        Assert.Equal(secret, ShamirSecretSharing.Combine(set.Shares.Take(k).ToArray(), k, set.KeyCheck));
        Assert.Equal(secret, ShamirSecretSharing.Combine(set.Shares.TakeLast(k).ToArray(), k, set.KeyCheck));
    }

    [Fact]
    public void Fewer_than_k_shares_fail()
    {
        var set = ShamirSecretSharing.Split(Secret(), 3, 5);
        Assert.Throws<ShamirException>(() => ShamirSecretSharing.Combine(set.Shares.Take(2).ToArray(), 3, set.KeyCheck));
    }

    [Fact]
    public void K_minus_one_shares_presented_as_k_do_not_reconstruct()
    {
        var secret = Secret();
        var set = ShamirSecretSharing.Split(secret, 3, 5);
        // Attacker lowers the claimed threshold to 2 with only 2 shares: the key check refuses.
        Assert.Throws<ShamirException>(() => ShamirSecretSharing.Combine(set.Shares.Take(2).ToArray(), 2, set.KeyCheck));
    }

    [Fact]
    public void A_reused_share_is_refused()
    {
        var set = ShamirSecretSharing.Split(Secret(), 2, 3);
        var reused = new[] { set.Shares[0], set.Shares[0] };
        Assert.Throws<ShamirException>(() => ShamirSecretSharing.Combine(reused, 2, set.KeyCheck));
    }

    [Fact]
    public void A_tampered_share_is_refused()
    {
        var set = ShamirSecretSharing.Split(Secret(), 2, 3);
        var bad = new RecoveryShare(set.Shares[1].Index, (byte[])set.Shares[1].Value.Clone());
        bad.Value[0] ^= 0x01;
        Assert.Throws<ShamirException>(() => ShamirSecretSharing.Combine([set.Shares[0], bad], 2, set.KeyCheck));
    }

    [Fact]
    public void Shares_from_different_splits_do_not_mix()
    {
        var a = ShamirSecretSharing.Split(Secret(), 2, 3);
        var b = ShamirSecretSharing.Split(Secret(), 2, 3);
        Assert.Throws<ShamirException>(() => ShamirSecretSharing.Combine([a.Shares[0], b.Shares[1]], 2, a.KeyCheck));
    }

    [Fact]
    public void Invalid_arguments_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ShamirSecretSharing.Split(Secret(), 4, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => ShamirSecretSharing.Split(Secret(), 0, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => ShamirSecretSharing.Split(Secret(), 2, 256));
        Assert.Throws<ArgumentException>(() => ShamirSecretSharing.Split([], 2, 3));
    }

    [Fact]
    public void Settings_default_to_the_protective_policy_and_enforce_floors()
    {
        Assert.Equal(QuorumPolicy.Default, new QuorumSettings().ToPolicy());
        Assert.Throws<ArgumentOutOfRangeException>(() => new QuorumSettings { Threshold = 1 }.ToPolicy());
        Assert.Throws<ArgumentOutOfRangeException>(() => new QuorumSettings { RecoveryTimeLockHours = 1 }.ToPolicy());
    }
}
