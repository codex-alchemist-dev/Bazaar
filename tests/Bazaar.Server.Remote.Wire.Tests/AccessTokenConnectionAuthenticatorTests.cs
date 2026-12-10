using Bazaar.Server.Components.Remote;
using Bazaar.Server.Identity.Signing;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.Remote.Wire.Tests;

/// <summary>Hands out the claims of a fixed set of tokens; any other string is unknown. Throws for the token "boom".</summary>
internal sealed class FakeAccessTokenSigner : IAccessTokenSigner
{
    private readonly Dictionary<string, AccessTokenClaims> _tokens = [];

    public void Add(string token, AccessTokenClaims claims) => _tokens[token] = claims;

    public ValueTask<string> SignAsync(Guid deviceId, Guid humanId, DateTimeOffset expiresAt, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public ValueTask<AccessTokenClaims?> VerifyAsync(string token, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (token == "boom") throw new InvalidOperationException("signing key store unreachable");
        return ValueTask.FromResult(_tokens.TryGetValue(token, out var claims) ? claims : null);
    }
}

public sealed class AccessTokenConnectionAuthenticatorTests
{
    private static readonly DateTimeOffset _start = new(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _expires = _start.AddMinutes(15);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Seeded(InMemoryRefreshCredentialStore Store, FakeAccessTokenSigner Signer, Guid DeviceId, Guid HumanId);

    /// <summary>A device of one human, with the human's role. The token for it is registered with the signer under <paramref name="token"/>.</summary>
    private static async Task<Seeded> SeedAsync(string role = "coworker", string token = "token-alpha")
    {
        var store = new InMemoryRefreshCredentialStore();
        var deviceId = Guid.CreateVersion7(_start);
        var humanId = Guid.CreateVersion7(_start);
        store.SetHuman(new HumanRecord(humanId, "Ada", role, "active"));
        await store.CreateDeviceAsync(
            new DeviceRecord(deviceId, humanId, "test device", "linux", Revision: 1, RevokedAt: null),
            Guid.CreateVersion7(_start),
            RefreshCredentialSecret.Hash(RefreshCredentialSecret.Generate()),
            _start,
            _start.AddDays(30),
            Ct);

        var signer = new FakeAccessTokenSigner();
        signer.Add(token, new AccessTokenClaims(deviceId, humanId, _expires));
        return new Seeded(store, signer, deviceId, humanId);
    }

    private static AccessTokenConnectionAuthenticator Authenticator(Seeded s) =>
        new(s.Signer, new SignedInPersonLookup(s.Store));

    private static DeviceInfo Device(Guid deviceId) => new(deviceId.ToString("D"), "linux", "test-build");

    [Fact]
    public async Task Valid_token_for_an_active_coworker_is_accepted_as_a_human()
    {
        var s = await SeedAsync();

        var result = await Authenticator(s).AuthenticateAsync(new HelloCredential("token-alpha"), Device(s.DeviceId), Ct);

        Assert.True(result.Ok);
        Assert.NotNull(result.Principal);
        Assert.Equal("human", result.Principal.Kind);
        Assert.Equal(s.HumanId, result.Principal.Id);
        Assert.Equal(s.DeviceId.ToString("D"), result.DeviceId);
        Assert.Equal(_expires, result.ExpiresAt);
        Assert.Null(result.Reason);
    }

    [Fact]
    public async Task A_token_issued_before_a_sign_out_and_resume_is_refused()
    {
        var s = await SeedAsync();
        await s.Store.SignOutDeviceAsync(s.DeviceId, _start, Ct);
        await s.Store.TryResumeDeviceAsync(s.DeviceId, s.HumanId, Guid.CreateVersion7(_start), [1, 2, 3], _start, _start.AddDays(30), Ct);

        var result = await Authenticator(s).AuthenticateAsync(new HelloCredential("token-alpha"), Device(s.DeviceId), Ct);

        Assert.False(result.Ok);
    }

    [Fact]
    public async Task Owner_role_is_accepted_with_kind_owner()
    {
        var s = await SeedAsync(role: "owner");

        var result = await Authenticator(s).AuthenticateAsync(new HelloCredential("token-alpha"), Device(s.DeviceId), Ct);

        Assert.True(result.Ok);
        Assert.Equal("owner", result.Principal!.Kind);
        Assert.Equal(s.HumanId, result.Principal.Id);
    }

    [Theory]
    [InlineData("Bearer token-alpha")]
    [InlineData("bearer token-alpha")]
    [InlineData("BEARER token-alpha")]
    [InlineData("  token-alpha  ")]
    public async Task Bearer_prefix_in_any_case_is_stripped(string presented)
    {
        var s = await SeedAsync();

        var result = await Authenticator(s).AuthenticateAsync(new HelloCredential(presented), Device(s.DeviceId), Ct);

        Assert.True(result.Ok);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Bearer ")]
    [InlineData("Bearer    ")]
    public async Task Missing_empty_or_whitespace_credential_is_refused(string? presented)
    {
        var s = await SeedAsync();
        var credential = presented is null ? null : new HelloCredential(presented);

        var result = await Authenticator(s).AuthenticateAsync(credential, Device(s.DeviceId), Ct);

        Assert.False(result.Ok);
        Assert.Null(result.Principal);
    }

    [Fact]
    public async Task Unknown_token_is_refused()
    {
        var s = await SeedAsync();

        var result = await Authenticator(s).AuthenticateAsync(new HelloCredential("token-unknown"), Device(s.DeviceId), Ct);

        Assert.False(result.Ok);
        Assert.Null(result.Principal);
    }

    [Fact]
    public async Task Revoked_device_is_refused()
    {
        var s = await SeedAsync();
        await s.Store.RevokeDeviceAsync(s.DeviceId, _start.AddHours(1), Ct);

        var result = await Authenticator(s).AuthenticateAsync(new HelloCredential("token-alpha"), Device(s.DeviceId), Ct);

        Assert.False(result.Ok);
        Assert.Null(result.Principal);
    }

    [Fact]
    public async Task Suspended_human_is_refused()
    {
        var s = await SeedAsync();
        s.Store.SetHuman(new HumanRecord(s.HumanId, "Ada", "coworker", "suspended"));

        var result = await Authenticator(s).AuthenticateAsync(new HelloCredential("token-alpha"), Device(s.DeviceId), Ct);

        Assert.False(result.Ok);
        Assert.Null(result.Principal);
    }

    [Fact]
    public async Task Removed_human_is_refused()
    {
        var s = await SeedAsync();
        s.Store.SetHuman(new HumanRecord(s.HumanId, "Ada", "coworker", "removed"));

        var result = await Authenticator(s).AuthenticateAsync(new HelloCredential("token-alpha"), Device(s.DeviceId), Ct);

        Assert.False(result.Ok);
        Assert.Null(result.Principal);
    }

    [Fact]
    public async Task Token_naming_a_different_human_than_the_device_owner_is_refused()
    {
        var s = await SeedAsync();
        var stranger = Guid.CreateVersion7(_start);
        s.Signer.Add("token-stranger", new AccessTokenClaims(s.DeviceId, stranger, _expires));

        var result = await Authenticator(s).AuthenticateAsync(new HelloCredential("token-stranger"), Device(s.DeviceId), Ct);

        Assert.False(result.Ok);
        Assert.Null(result.Principal);
    }

    [Fact]
    public async Task Signer_that_throws_fails_closed_without_propagating()
    {
        var s = await SeedAsync();

        var result = await Authenticator(s).AuthenticateAsync(new HelloCredential("boom"), Device(s.DeviceId), Ct);

        Assert.False(result.Ok);
        Assert.Null(result.Principal);
        Assert.NotNull(result.Reason);
        Assert.Contains("InvalidOperationException", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancellation_propagates_as_OperationCanceledException()
    {
        var s = await SeedAsync();
        var cancelled = new CancellationToken(canceled: true);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => Authenticator(s).AuthenticateAsync(new HelloCredential("token-alpha"), Device(s.DeviceId), cancelled).AsTask());
    }

    [Theory]
    [InlineData("token-alpha")]
    [InlineData("Bearer token-alpha")]
    [InlineData("token-unknown")]
    public async Task Failure_reason_never_contains_the_token_text(string presented)
    {
        var s = await SeedAsync();
        await s.Store.RevokeDeviceAsync(s.DeviceId, _start.AddHours(1), Ct);
        var secretText = presented.Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase);

        var result = await Authenticator(s).AuthenticateAsync(new HelloCredential(presented), Device(s.DeviceId), Ct);

        Assert.False(result.Ok);
        Assert.DoesNotContain(secretText, result.Reason ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failure_reason_does_not_leak_text_from_a_throwing_signer()
    {
        var s = await SeedAsync();

        var result = await Authenticator(s).AuthenticateAsync(new HelloCredential("boom"), Device(s.DeviceId), Ct);

        Assert.False(result.Ok);
        Assert.DoesNotContain("boom", result.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("unreachable", result.Reason ?? string.Empty, StringComparison.Ordinal);
    }
}
