using Bazaar.Approvals;
using Bazaar.Server.Biometric;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AuditAnomaly.Biometric.Tests;

public sealed class OwnerBiometricUndoCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid _owner = Guid.NewGuid();
    private static readonly BiometricAssertion _assertion = new(1, [1], [2], [3], [4]);

    private sealed class Verifier(BiometricVerdict verdict) : IBiometricAssertionVerifier
    {
        public int Calls { get; private set; }
        public bool? HighRisk { get; private set; }

        public Task<BiometricVerdict> VerifyAsync(BiometricAssertion assertion, OwnerPayload payload, bool highRisk, DateTimeOffset now, CancellationToken ct = default)
        {
            Calls++;
            HighRisk = highRisk;
            return Task.FromResult(verdict);
        }
    }

    /// <summary>A verifier that accepts an assertion once, like the real sign counter does.</summary>
    private sealed class OnceVerifier : IBiometricAssertionVerifier
    {
        private bool _used;

        public Task<BiometricVerdict> VerifyAsync(BiometricAssertion assertion, OwnerPayload payload, bool highRisk, DateTimeOffset now, CancellationToken ct = default)
        {
            var verdict = _used ? BiometricVerdict.SignCountReplay : BiometricVerdict.Valid;
            _used = true;
            return Task.FromResult(verdict);
        }
    }

    private sealed class Source(UndoAssertion? value) : IUndoAssertionSource
    {
        public Task<UndoAssertion?> TakeAsync(string principalId, string purpose, CancellationToken ct) => Task.FromResult(value);
    }

    private static UndoAssertion Undo(Guid? human = null) =>
        new(_assertion, new OwnerPayload("containment.undo", Guid.NewGuid(), [9], null, human ?? _owner, "device-1",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5), new byte[16]));

    [Fact]
    public async Task A_valid_assertion_for_the_owner_passes_as_high_risk()
    {
        var verifier = new Verifier(BiometricVerdict.Valid);
        var check = new OwnerBiometricUndoCheck(new Source(Undo()), verifier, TimeProvider.System);

        Assert.True(await check.VerifyAsync(_owner.ToString(), "undo containment x", Ct));
        Assert.True(verifier.HighRisk);
    }

    [Theory]
    [InlineData(BiometricVerdict.Malformed)]
    [InlineData(BiometricVerdict.BadSignature)]
    [InlineData(BiometricVerdict.ChallengeMismatch)]
    [InlineData(BiometricVerdict.SignCountReplay)]
    [InlineData(BiometricVerdict.LivenessMissing)]
    [InlineData(BiometricVerdict.FactorNotAllowed)]
    public async Task Any_verdict_but_valid_refuses(BiometricVerdict verdict)
    {
        var check = new OwnerBiometricUndoCheck(new Source(Undo()), new Verifier(verdict), TimeProvider.System);

        Assert.False(await check.VerifyAsync(_owner.ToString(), "p", Ct));
    }

    [Fact]
    public async Task No_assertion_is_refused_without_asking_the_verifier()
    {
        var verifier = new Verifier(BiometricVerdict.Valid);

        Assert.False(await new OwnerBiometricUndoCheck(new Source(null), verifier, TimeProvider.System).VerifyAsync(_owner.ToString(), "p", Ct));
        Assert.Equal(0, verifier.Calls);
    }

    [Fact]
    public async Task An_assertion_for_another_human_or_a_non_human_requester_is_refused()
    {
        var verifier = new Verifier(BiometricVerdict.Valid);
        var other = new OwnerBiometricUndoCheck(new Source(Undo(Guid.NewGuid())), verifier, TimeProvider.System);

        Assert.False(await other.VerifyAsync(_owner.ToString(), "p", Ct));
        Assert.False(await new OwnerBiometricUndoCheck(new Source(Undo()), verifier, TimeProvider.System).VerifyAsync("agent-7", "p", Ct));
        Assert.Equal(0, verifier.Calls);
    }

    [Fact]
    public async Task Replaying_the_same_assertion_is_refused()
    {
        var check = new OwnerBiometricUndoCheck(new Source(Undo()), new OnceVerifier(), TimeProvider.System);

        Assert.True(await check.VerifyAsync(_owner.ToString(), "p", Ct));
        Assert.False(await check.VerifyAsync(_owner.ToString(), "p", Ct));
    }

    [Fact]
    public void Composed_with_the_verifier_and_a_source_the_real_check_replaces_the_fail_closed_default()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IBiometricCheck>(new FailClosedBiometricCheck());
        services.AddSingleton<IBiometricAssertionVerifier>(new Verifier(BiometricVerdict.Valid));
        services.AddSingleton<IUndoAssertionSource>(new Source(Undo()));
        new AuditAnomalyBiometricComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();

        Assert.IsType<OwnerBiometricUndoCheck>(sp.GetRequiredService<IBiometricCheck>());
    }

    [Fact]
    public async Task Without_the_verifier_the_check_fails_closed()
    {
        var services = new ServiceCollection();
        new AuditAnomalyBiometricComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();

        var check = sp.GetRequiredService<IBiometricCheck>();
        Assert.IsType<UnavailableUndoBiometricCheck>(check);
        Assert.False(await check.VerifyAsync(_owner.ToString(), "p", Ct));
    }
}
