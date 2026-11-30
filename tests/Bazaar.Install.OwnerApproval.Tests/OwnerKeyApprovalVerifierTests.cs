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
    private const string ModuleId = "com.example.weather";
    private const string Version = "1.0.0";
    private const string PublisherId = "publisher-a";
    private const string DeviceId = "owner-laptop.1";

    private static readonly string[] Permissions = ["net:api.example.com", "secret:weather/api-key"];

    [Fact]
    public void ValidSignatureOverTheApprovalFormVerifies()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, Permissions);
        var verifier = VerifierWith(DeviceId, key);

        Assert.True(verifier.Verify(form, Signed(key, form, DeviceId)));
    }

    [Fact]
    public void TamperedFormFails()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, Permissions);
        var tampered = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, ["net:evil.example.com"]);
        var verifier = VerifierWith(DeviceId, key);

        Assert.False(verifier.Verify(tampered, Signed(key, form, DeviceId)));
    }

    [Fact]
    public void SignatureFromAnotherKeyFails()
    {
        using var registered = NewKey();
        using var other = NewKey();
        var form = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, Permissions);
        var verifier = VerifierWith(DeviceId, registered);

        Assert.False(verifier.Verify(form, Signed(other, form, DeviceId)));
    }

    [Fact]
    public void UnknownDeviceFails()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, Permissions);
        var verifier = VerifierWith(DeviceId, key);

        Assert.False(verifier.Verify(form, Signed(key, form, "unknown-device")));
    }

    [Fact]
    public void RevokedKeyFails()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, Permissions);
        var registry = new FakeRegistry(new OwnerDeviceKey("owner", DeviceId, key.ExportSubjectPublicKeyInfo(), Revoked: true));

        Assert.False(new OwnerKeyApprovalVerifier(registry).Verify(form, Signed(key, form, DeviceId)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(63)]
    [InlineData(65)]
    public void WrongLengthSignatureFails(int length)
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, Permissions);
        var verifier = VerifierWith(DeviceId, key);

        Assert.False(verifier.Verify(form, new OwnerApprovalSignature(DeviceId, new byte[length])));
    }

    [Fact]
    public void NullSignatureBytesFail()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, Permissions);
        var verifier = VerifierWith(DeviceId, key);

        Assert.False(verifier.Verify(form, new OwnerApprovalSignature(DeviceId, null!)));
    }

    [Fact]
    public void NullSignatureFails()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, Permissions);
        var verifier = VerifierWith(DeviceId, key);

        Assert.False(verifier.Verify(form, null!));
    }

    [Fact]
    public void EmptyFormFails()
    {
        using var key = NewKey();
        var verifier = VerifierWith(DeviceId, key);

        Assert.False(verifier.Verify(ReadOnlySpan<byte>.Empty, Signed(key, [1, 2, 3], DeviceId)));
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
        var form = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, Permissions);
        var registry = new FakeRegistry(new OwnerDeviceKey("owner", keyId, key.ExportSubjectPublicKeyInfo()));

        Assert.False(new OwnerKeyApprovalVerifier(registry).Verify(form, Signed(key, form, keyId)));
    }

    [Fact]
    public void NullSignerKeyIdFails()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, Permissions);
        var verifier = VerifierWith(DeviceId, key);

        Assert.False(verifier.Verify(form, new OwnerApprovalSignature(null!, new byte[64])));
    }

    [Fact]
    public void RegistryThatThrowsFailsClosed()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, Permissions);
        var verifier = new OwnerKeyApprovalVerifier(new ThrowingRegistry());

        Assert.False(verifier.Verify(form, Signed(key, form, DeviceId)));
    }

    [Fact]
    public void MalformedPublicKeyFailsClosed()
    {
        using var key = NewKey();
        var form = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, Permissions);
        var registry = new FakeRegistry(new OwnerDeviceKey("owner", DeviceId, [1, 2, 3]));

        Assert.False(new OwnerKeyApprovalVerifier(registry).Verify(form, Signed(key, form, DeviceId)));
    }

    [Fact]
    public void ComponentRegistersTheVerifierAndReplacesTheFallback()
    {
        using var key = NewKey();
        var services = new ServiceCollection();
        services.AddSingleton<IOwnerKeyRegistry>(new FakeRegistry(new OwnerDeviceKey("owner", DeviceId, key.ExportSubjectPublicKeyInfo())));
        services.AddSingleton<IOwnerApprovalVerifier>(new DenyAllVerifier());

        new InstallOwnerApprovalComponent().AddServices(services, new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();
        var verifier = provider.GetRequiredService<IOwnerApprovalVerifier>();
        Assert.IsType<OwnerKeyApprovalVerifier>(verifier);

        var form = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, Permissions);
        Assert.True(verifier.Verify(form, Signed(key, form, DeviceId)));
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
        var verifier = VerifierWith(DeviceId, registered);
        var package = NewPackage();
        var form = ModuleApprovalForm.Build(ModuleId, Version, PublisherId, Permissions);
        var digest = Convert.ToHexStringLower(SHA256.HashData(form));

        var good = new ModulePermissionApprovalRecord(
            ModuleId, Version, Permissions, digest, DeviceId,
            Signed(registered, form, DeviceId).Signature, "owner", DateTimeOffset.UnixEpoch);
        var forged = new ModulePermissionApprovalRecord(
            ModuleId, Version, Permissions, digest, DeviceId,
            Signed(unregistered, form, DeviceId).Signature, "owner", DateTimeOffset.UnixEpoch);

        var granted = ModuleApprovalCheck.ApprovedFor(package, [good], verifier);
        Assert.Equal(Permissions.Order().ToArray(), granted.Order().ToArray());

        var none = ModuleApprovalCheck.ApprovedFor(package, [forged], verifier);
        Assert.Empty(none);
    }

    private static ModulePackage NewPackage() => new(
        ModuleId,
        Version,
        PublisherId,
        new HashSet<string>(Permissions, StringComparer.Ordinal),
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
        private readonly Dictionary<string, OwnerDeviceKey> byDevice = keys.ToDictionary(k => k.DeviceId, StringComparer.Ordinal);

        public Task<OwnerDeviceKey?> FindAsync(string deviceId, CancellationToken ct = default) =>
            Task.FromResult(byDevice.GetValueOrDefault(deviceId));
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
