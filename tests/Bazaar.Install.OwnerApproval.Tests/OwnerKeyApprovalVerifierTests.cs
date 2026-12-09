using System.Security.Cryptography;
using Bazaar.Approvals;
using Bazaar.Contracts.Modules;
using Bazaar.Install;
using Bazaar.Install.Abstractions;
using Bazaar.Install.OwnerApproval;
using Bazaar.Install.Trust;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Install.OwnerApproval.Tests;

public sealed class OwnerKeyApprovalVerifierTests
{
    private const string _moduleId = "com.example.weather";
    private const string _version = "1.0.0";
    private const string _publisherId = "publisher-a";
    private const string _deviceId = "owner-laptop.1";

    private static readonly string[] _permissions = ["net:api.example.com", "secret:weather/api-key"];

    [Fact]
    public void ValidSignatureOverTheApprovalFormVerifies()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, _permissions);
        var verifier = VerifierWith(_deviceId, key);

        Assert.True(verifier.Verify(form, Signed(key, form, _deviceId)));
    }

    [Fact]
    public void TamperedFormFails()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, _permissions);
        var tampered = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, ["net:evil.example.com"]);
        var verifier = VerifierWith(_deviceId, key);

        Assert.False(verifier.Verify(tampered, Signed(key, form, _deviceId)));
    }

    [Fact]
    public void SignatureFromAnotherKeyFails()
    {
        using var registered = NewKey();
        using var other = NewKey();
        var form = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, _permissions);
        var verifier = VerifierWith(_deviceId, registered);

        Assert.False(verifier.Verify(form, Signed(other, form, _deviceId)));
    }

    [Fact]
    public void UnknownDeviceFails()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, _permissions);
        var verifier = VerifierWith(_deviceId, key);

        Assert.False(verifier.Verify(form, Signed(key, form, "unknown-device")));
    }

    [Fact]
    public void RevokedKeyFails()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, _permissions);
        var registry = new FakeRegistry(new OwnerDeviceKey("owner", _deviceId, key.ExportSubjectPublicKeyInfo(), Revoked: true));

        Assert.False(new OwnerKeyApprovalVerifier(registry).Verify(form, Signed(key, form, _deviceId)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(63)]
    [InlineData(65)]
    public void WrongLengthSignatureFails(int length)
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, _permissions);
        var verifier = VerifierWith(_deviceId, key);

        Assert.False(verifier.Verify(form, new OwnerApprovalSignature(_deviceId, new byte[length])));
    }

    [Fact]
    public void NullSignatureBytesFail()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, _permissions);
        var verifier = VerifierWith(_deviceId, key);

        Assert.False(verifier.Verify(form, new OwnerApprovalSignature(_deviceId, null!)));
    }

    [Fact]
    public void NullSignatureFails()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, _permissions);
        var verifier = VerifierWith(_deviceId, key);

        Assert.False(verifier.Verify(form, null!));
    }

    [Fact]
    public void EmptyFormFails()
    {
        using var key = NewKey();
        var verifier = VerifierWith(_deviceId, key);

        Assert.False(verifier.Verify(ReadOnlySpan<byte>.Empty, Signed(key, [1, 2, 3], _deviceId)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad id")]
    [InlineData("bad/id")]
    [InlineData("bad\u0000id")]
    [InlineData("device-é")]
    [InlineData("device-id\n")]
    public void MalformedKeyIdFails(string keyId)
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, _permissions);
        var registry = new FakeRegistry(new OwnerDeviceKey("owner", keyId, key.ExportSubjectPublicKeyInfo()));

        Assert.False(new OwnerKeyApprovalVerifier(registry).Verify(form, Signed(key, form, keyId)));
    }

    [Fact]
    public void NullSignerKeyIdFails()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, _permissions);
        var verifier = VerifierWith(_deviceId, key);

        Assert.False(verifier.Verify(form, new OwnerApprovalSignature(null!, new byte[64])));
    }

    [Fact]
    public void RegistryThatThrowsFailsClosed()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, _permissions);
        var verifier = new OwnerKeyApprovalVerifier(new ThrowingRegistry());

        Assert.False(verifier.Verify(form, Signed(key, form, _deviceId)));
    }

    [Fact]
    public void MalformedPublicKeyFailsClosed()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, _permissions);
        var registry = new FakeRegistry(new OwnerDeviceKey("owner", _deviceId, [1, 2, 3]));

        Assert.False(new OwnerKeyApprovalVerifier(registry).Verify(form, Signed(key, form, _deviceId)));
    }

    [Fact]
    public void ComponentRegistersTheVerifierAndReplacesTheFallback()
    {
        using var key = NewKey();
        var services = new ServiceCollection();
        services.AddSingleton<IOwnerKeyRegistry>(new FakeRegistry(new OwnerDeviceKey("owner", _deviceId, key.ExportSubjectPublicKeyInfo())));
        services.AddSingleton<IOwnerApprovalVerifier>(new DenyAllVerifier());

        new InstallOwnerApprovalComponent().AddServices(services, new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();
        var verifier = provider.GetRequiredService<IOwnerApprovalVerifier>();
        Assert.IsType<OwnerKeyApprovalVerifier>(verifier);

        var form = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, _permissions);
        Assert.True(verifier.Verify(form, Signed(key, form, _deviceId)));
    }

    [Fact]
    public void ComponentRejectsNullArguments()
    {
        var component = new InstallOwnerApprovalComponent();
        Assert.Throws<ArgumentNullException>(() => component.AddServices(null!, new ConfigurationBuilder().Build()));
        Assert.Throws<ArgumentNullException>(() => component.AddServices(new ServiceCollection(), null!));
    }

    [Fact]
    public void ModuleApprovalCheckGrantsOnlyForRegisteredSigner()
    {
        using var registered = NewKey();
        using var unregistered = NewKey();
        var verifier = VerifierWith(_deviceId, registered);
        var package = NewPackage();
        var form = ModuleApprovalForm.Build(_moduleId, _version, _publisherId, _permissions);
        var digest = Convert.ToHexStringLower(SHA256.HashData(form));

        var good = new ModulePermissionApprovalRecord(
            _moduleId, _version, _permissions, digest, _deviceId,
            Signed(registered, form, _deviceId).Signature, "owner", DateTimeOffset.UnixEpoch);
        var forged = new ModulePermissionApprovalRecord(
            _moduleId, _version, _permissions, digest, _deviceId,
            Signed(unregistered, form, _deviceId).Signature, "owner", DateTimeOffset.UnixEpoch);

        var granted = ModuleApprovalCheck.ApprovedFor(package, [good], verifier);
        Assert.Equal(_permissions.Order().ToArray(), granted.Order().ToArray());

        var none = ModuleApprovalCheck.ApprovedFor(package, [forged], verifier);
        Assert.Empty(none);
    }

    private static ModulePackage NewPackage() => new(
        _moduleId,
        _version,
        _publisherId,
        new HashSet<string>(_permissions, StringComparer.Ordinal),
        new string('a', 64),
        "publisher-key",
        new HostRequirements(HostRequirements.CurrentSchemaVersion, ["windows"], ["x64"], []),
        new byte[64]);

    private static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private static OwnerKeyApprovalVerifier VerifierWith(string deviceId, ECDsa key) =>
        new(new FakeRegistry(new OwnerDeviceKey("owner", deviceId, key.ExportSubjectPublicKeyInfo())));

    private static OwnerApprovalSignature Signed(ECDsa key, byte[] form, string keyId) =>
        new(keyId, key.SignData(form, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

    private sealed class FakeRegistry(params OwnerDeviceKey[] keys) : IOwnerKeyRegistry
    {
        private readonly Dictionary<string, OwnerDeviceKey> _byDevice = keys.ToDictionary(k => k.DeviceId, StringComparer.Ordinal);

        public Task<OwnerDeviceKey?> FindAsync(string deviceId, CancellationToken ct = default) =>
            Task.FromResult(_byDevice.GetValueOrDefault(deviceId));
    }

    private sealed class ThrowingRegistry : IOwnerKeyRegistry
    {
        public Task<OwnerDeviceKey?> FindAsync(string deviceId, CancellationToken ct = default) =>
            throw new InvalidOperationException("registry unavailable");
    }

    private sealed class DenyAllVerifier : IOwnerApprovalVerifier
    {
        public bool Verify(ReadOnlySpan<byte> approvalForm, OwnerApprovalSignature signature) => false;
    }
}
