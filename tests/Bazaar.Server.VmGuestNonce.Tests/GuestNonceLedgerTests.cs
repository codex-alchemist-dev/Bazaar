using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.VmGuestNonce.Tests;

public class GuestNonceLedgerTests
{
    private static readonly DateTimeOffset _start = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

    private static GuestNonceLedger NewLedger(out FakeTimeProvider time, out RecordingStore store, GuestNonceOptions? options = null)
    {
        time = new FakeTimeProvider(_start);
        store = new RecordingStore(new InMemoryGuestNonceStore());
        return new GuestNonceLedger(store, options ?? new GuestNonceOptions(), time);
    }

    [Fact]
    public async Task Issued_nonce_verifies_once_and_a_second_presentation_fails()
    {
        var ledger = NewLedger(out _, out _);
        var vm = Guid.NewGuid();
        var issued = await ledger.IssueAsync(vm, default);

        Assert.True(await ledger.VerifyAndConsumeAsync(vm, issued.Value, default));
        Assert.False(await ledger.VerifyAndConsumeAsync(vm, issued.Value, default));
    }

    [Fact]
    public async Task Issued_value_is_43_base64url_characters_for_32_random_bytes()
    {
        var ledger = NewLedger(out _, out _);
        var issued = await ledger.IssueAsync(Guid.NewGuid(), default);

        Assert.Equal(43, issued.Value.Length);
        Assert.DoesNotContain('+', issued.Value);
        Assert.DoesNotContain('/', issued.Value);
        Assert.DoesNotContain('=', issued.Value);
        Assert.Equal(32, Convert.FromBase64String(issued.Value.Replace('-', '+').Replace('_', '/') + "=").Length);
    }

    [Fact]
    public async Task Issued_expiry_is_now_plus_the_default_ten_minutes()
    {
        var ledger = NewLedger(out _, out _);
        var issued = await ledger.IssueAsync(Guid.NewGuid(), default);

        Assert.Equal(_start.AddMinutes(10), issued.ExpiresAt);
    }

    [Fact]
    public async Task Wrong_value_is_refused_and_does_not_use_up_the_real_nonce()
    {
        var ledger = NewLedger(out _, out _);
        var vm = Guid.NewGuid();
        var issued = await ledger.IssueAsync(vm, default);

        Assert.False(await ledger.VerifyAndConsumeAsync(vm, "not-the-nonce", default));
        Assert.True(await ledger.VerifyAndConsumeAsync(vm, issued.Value, default));
    }

    [Fact]
    public async Task Nonce_issued_for_one_VM_is_refused_for_another()
    {
        var ledger = NewLedger(out _, out _);
        var vmA = Guid.NewGuid();
        var vmB = Guid.NewGuid();
        var issued = await ledger.IssueAsync(vmA, default);

        Assert.False(await ledger.VerifyAndConsumeAsync(vmB, issued.Value, default));
        Assert.True(await ledger.VerifyAndConsumeAsync(vmA, issued.Value, default));
    }

    [Fact]
    public async Task Nonce_is_refused_once_its_lifetime_has_passed()
    {
        var ledger = NewLedger(out var time, out _);
        var vm = Guid.NewGuid();
        var issued = await ledger.IssueAsync(vm, default);

        time.Advance(TimeSpan.FromMinutes(10));

        Assert.False(await ledger.VerifyAndConsumeAsync(vm, issued.Value, default));
    }

    [Fact]
    public async Task Nonce_is_accepted_just_before_its_lifetime_ends()
    {
        var ledger = NewLedger(out var time, out _);
        var vm = Guid.NewGuid();
        var issued = await ledger.IssueAsync(vm, default);

        time.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromMilliseconds(1));

        Assert.True(await ledger.VerifyAndConsumeAsync(vm, issued.Value, default));
    }

    [Fact]
    public async Task Reissuing_kills_the_earlier_nonce()
    {
        var ledger = NewLedger(out _, out _);
        var vm = Guid.NewGuid();
        var first = await ledger.IssueAsync(vm, default);
        var second = await ledger.IssueAsync(vm, default);

        Assert.False(await ledger.VerifyAndConsumeAsync(vm, first.Value, default));
        Assert.True(await ledger.VerifyAndConsumeAsync(vm, second.Value, default));
    }

    [Fact]
    public async Task Revoke_kills_the_nonce()
    {
        var ledger = NewLedger(out _, out _);
        var vm = Guid.NewGuid();
        var issued = await ledger.IssueAsync(vm, default);

        await ledger.RevokeAsync(vm, default);

        Assert.False(await ledger.VerifyAndConsumeAsync(vm, issued.Value, default));
    }

    [Fact]
    public async Task Revoking_a_VM_with_no_nonce_is_not_an_error()
    {
        var ledger = NewLedger(out _, out _);

        await ledger.RevokeAsync(Guid.NewGuid(), default);
    }

    [Fact]
    public async Task HasPending_follows_issue_consume_expiry_and_revoke()
    {
        var ledger = NewLedger(out var time, out _);
        var vm = Guid.NewGuid();

        Assert.False(await ledger.HasPendingAsync(vm, default));

        var issued = await ledger.IssueAsync(vm, default);
        Assert.True(await ledger.HasPendingAsync(vm, default));

        Assert.True(await ledger.VerifyAndConsumeAsync(vm, issued.Value, default));
        Assert.False(await ledger.HasPendingAsync(vm, default));

        var second = await ledger.IssueAsync(vm, default);
        Assert.True(await ledger.HasPendingAsync(vm, default));

        time.Advance(TimeSpan.FromMinutes(10));
        Assert.False(await ledger.HasPendingAsync(vm, default));

        var third = await ledger.IssueAsync(vm, default);
        Assert.True(await ledger.HasPendingAsync(vm, default));

        await ledger.RevokeAsync(vm, default);
        Assert.False(await ledger.HasPendingAsync(vm, default));
        Assert.False(await ledger.VerifyAndConsumeAsync(vm, third.Value, default));
        Assert.NotEqual(second.Value, third.Value);
    }

    [Fact]
    public async Task A_hundred_parallel_presentations_let_exactly_one_through()
    {
        var ledger = NewLedger(out _, out _);
        var vm = Guid.NewGuid();
        var issued = await ledger.IssueAsync(vm, default);

        var tasks = Enumerable.Range(0, 100)
            .Select(_ => Task.Run(async () => await ledger.VerifyAndConsumeAsync(vm, issued.Value, default)))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(r => r));
    }

    [Fact]
    public async Task The_store_is_given_only_the_hash_of_the_nonce()
    {
        var ledger = NewLedger(out _, out var store);
        var vm = Guid.NewGuid();
        var issued = await ledger.IssueAsync(vm, default);

        var record = Assert.Single(store.Upserts);
        var plaintext = Encoding.UTF8.GetBytes(issued.Value);

        Assert.Equal(vm, record.VmId);
        Assert.Equal(32, record.Hash.Length);
        Assert.Equal(SHA256.HashData(plaintext), record.Hash);
        Assert.NotEqual(plaintext, record.Hash);
        Assert.False(record.Hash.AsSpan().IndexOf(plaintext) >= 0);
        Assert.Null(record.ConsumedAt);
        Assert.DoesNotContain(issued.Value, record.ToString());
    }

    [Fact]
    public async Task IssuedGuestNonce_ToString_does_not_contain_the_value()
    {
        var ledger = NewLedger(out _, out _);
        var issued = await ledger.IssueAsync(Guid.NewGuid(), default);

        var text = issued.ToString();

        Assert.DoesNotContain(issued.Value, text);
        Assert.Contains("ExpiresAt", text);
    }

    [Fact]
    public async Task Empty_presentation_is_refused_without_touching_the_store()
    {
        var ledger = NewLedger(out _, out var store);
        var vm = Guid.NewGuid();
        await ledger.IssueAsync(vm, default);

        Assert.False(await ledger.VerifyAndConsumeAsync(vm, string.Empty, default));
        Assert.Equal(0, store.ConsumeCalls);
    }

    [Fact]
    public async Task Null_presentation_is_refused_without_touching_the_store()
    {
        var ledger = NewLedger(out _, out var store);

        Assert.False(await ledger.VerifyAndConsumeAsync(Guid.NewGuid(), null!, default));
        Assert.Equal(0, store.ConsumeCalls);
    }

    [Fact]
    public async Task Oversized_presentation_is_refused_without_touching_the_store()
    {
        var ledger = NewLedger(out _, out var store);
        var vm = Guid.NewGuid();
        var issued = await ledger.IssueAsync(vm, default);
        var huge = issued.Value + new string('x', GuestNonceLedger.MaxPresentedLength);

        Assert.False(await ledger.VerifyAndConsumeAsync(vm, huge, default));
        Assert.Equal(0, store.ConsumeCalls);
        Assert.True(await ledger.HasPendingAsync(vm, default));
    }

    [Fact]
    public async Task Presentation_at_the_length_limit_reaches_the_store()
    {
        var ledger = NewLedger(out _, out var store);
        var vm = Guid.NewGuid();
        await ledger.IssueAsync(vm, default);

        Assert.False(await ledger.VerifyAndConsumeAsync(vm, new string('x', GuestNonceLedger.MaxPresentedLength), default));
        Assert.Equal(1, store.ConsumeCalls);
    }

    [Fact]
    public void Lifetime_defaults_to_ten_minutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), new GuestNonceOptions().Lifetime);
    }

    [Fact]
    public void Lifetime_outside_30_seconds_to_one_hour_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GuestNonceOptions { Lifetime = TimeSpan.FromSeconds(29) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GuestNonceOptions { Lifetime = TimeSpan.FromHours(1) + TimeSpan.FromMilliseconds(1) });
    }

    [Fact]
    public void Lifetime_at_the_limits_is_accepted()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), new GuestNonceOptions { Lifetime = TimeSpan.FromSeconds(30) }.Lifetime);
        Assert.Equal(TimeSpan.FromHours(1), new GuestNonceOptions { Lifetime = TimeSpan.FromHours(1) }.Lifetime);
    }
}
