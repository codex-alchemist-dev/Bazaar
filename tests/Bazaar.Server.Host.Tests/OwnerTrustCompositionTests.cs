using System.Security.Cryptography;
using Bazaar.Approvals;
using Bazaar.Contracts.Modules;
using Bazaar.Install;
using Bazaar.Install.Abstractions;
using Bazaar.Install.OwnerApproval;
using Bazaar.Install.Trust;
using Bazaar.Server.Host.Composition;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// Doc 42 D9 and doc 48 section 1 on the host's composition: the host components replace the module host's fail-closed fallbacks, so a
/// permission approval signed by an enrolled owner device key installs a module, and an approval signed by any other key does not.
/// </summary>
public sealed class OwnerTrustCompositionTests : IDisposable
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly HostRequirements _requirements = new(1, ["linux"], ["x64"], []);
    private static readonly HostFacts _host = new("linux", "x64", new HashSet<string>(StringComparer.Ordinal));
    private readonly ECDsa _publisher = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _ownerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly Guid _ownerDevice = Guid.NewGuid();

    public void Dispose()
    {
        _publisher.Dispose();
        _ownerKey.Dispose();
    }

    [Fact]
    public void The_host_ships_the_owner_trust_components()
    {
        var ids = HostComponents.All.Select(c => c.Manifest.Id).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("install-owner-approval", ids);
        Assert.Contains("install-postgres", ids);
        Assert.Contains("biometric", ids);
        Assert.Contains("device-enrolment", ids);
        Assert.Contains("sealed-passport", ids);
        Assert.Contains("sealed-bootstrap", ids);
    }

    [Fact]
    public async Task A_signed_owner_approval_installs_a_module_and_a_foreign_signature_does_not()
    {
        var (provider, store) = Compose(enrolOwner: true);
        var package = SignedPackage();
        var service = provider.GetRequiredService<ModuleInstallService>();

        await Approve(provider, package, _ownerKey);
        var installed = await service.InstallAsync(package, _host, "owner", TestContext.Current.CancellationToken);

        Assert.IsType<ModuleInstallResult.Installed>(installed);
        Assert.IsType<OwnerKeyApprovalVerifier>(provider.GetRequiredService<IOwnerApprovalVerifier>());

        store.Approvals.Clear();
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await Approve(provider, package, stranger);
        var refused = await service.InstallAsync(package, _host, "owner", TestContext.Current.CancellationToken);

        Assert.IsType<ModuleInstallResult.RefusedUnapproved>(refused);
    }

    [Fact]
    public async Task Without_an_enrolled_owner_key_nothing_installs()
    {
        var (provider, _) = Compose(enrolOwner: false);
        var package = SignedPackage();

        await Approve(provider, package, _ownerKey);
        var result = await provider.GetRequiredService<ModuleInstallService>().InstallAsync(package, _host, "owner", TestContext.Current.CancellationToken);

        Assert.IsType<ModuleInstallResult.RefusedUnapproved>(result);
    }

    private (ServiceProvider Provider, MemoryInstallStore Store) Compose(bool enrolOwner)
    {
        var keys = new MemoryKeys();
        if (enrolOwner)
        {
            keys.Add(new OwnerDeviceKey(Guid.NewGuid().ToString("D"), _ownerDevice.ToString("D"), _ownerKey.ExportSubjectPublicKeyInfo()));
        }

        var trust = new InMemoryTrustedKeyStore();
        trust.Add(new TrustedModuleKey("publisher-key", "publisher", _publisher, _now.AddYears(-1), _now.AddYears(1)) { ModuleIdScopes = ["bazaar"] });
        var store = new MemoryInstallStore();
        var services = new ServiceCollection();
        services.AddSingleton<IOwnerKeyRegistry>(keys);
        services.AddSingleton<ITrustedKeyStore>(trust);
        services.AddSingleton<IModuleInstallStore>(store);
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(_now));
        services.AddSingleton<IModuleSignatureVerifier, EcdsaModuleSignatureVerifier>();
        // What the module host wiring registers first, then what the host components register over it.
        services.TryAddSingleton<IOwnerApprovalVerifier, DenyAllOwnerApprovalVerifier>();
        new InstallOwnerApprovalComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddSingleton<ModuleInstallService>();
        return (services.BuildServiceProvider(), store);
    }

    private ModulePackage SignedPackage()
    {
        var unsigned = new ModulePackage("bazaar.weather", "0.1.0", "publisher", new HashSet<string>(["storage:local"], StringComparer.Ordinal), new string('a', 64), "publisher-key", _requirements, []);
        return unsigned with { Signature = _publisher.SignData(ModuleCanonicalForm.Build(unsigned), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation) };
    }

    /// <summary>Stores one approval signed by <paramref name="signer"/>, as the owner's device would.</summary>
    private async Task Approve(ServiceProvider provider, ModulePackage package, ECDsa signer)
    {
        var store = provider.GetRequiredService<IModuleInstallStore>();
        var approvals = new ModuleApprovalService(
            provider.GetRequiredService<IModuleSignatureVerifier>(),
            store,
            new DeviceSigner(signer, _ownerDevice.ToString("D")),
            new FakeTimeProvider(_now));
        Assert.IsType<ModuleApprovalResult.Recorded>(await approvals.ApproveAsync(package, ["storage:local"], "owner", TestContext.Current.CancellationToken));
    }

    private sealed class DeviceSigner(ECDsa key, string deviceId) : IOwnerApprovalSigner
    {
        public Task<OwnerApprovalSignature?> SignAsync(ReadOnlyMemory<byte> approvalForm, string ownerActor, CancellationToken ct = default) =>
            Task.FromResult<OwnerApprovalSignature?>(new OwnerApprovalSignature(deviceId, key.SignData(approvalForm.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }

    private sealed class MemoryKeys : IOwnerKeyRegistry
    {
        private readonly Dictionary<string, OwnerDeviceKey> _keys = new(StringComparer.Ordinal);

        public void Add(OwnerDeviceKey key) => _keys[key.DeviceId] = key;

        public Task<OwnerDeviceKey?> FindAsync(string deviceId, CancellationToken ct = default) => Task.FromResult(_keys.GetValueOrDefault(deviceId));
    }

    private sealed class MemoryInstallStore : IModuleInstallStore
    {
        public List<ModulePermissionApprovalRecord> Approvals { get; } = [];

        public Task RecordInstalledAsync(InstallAuditEntry entry, CancellationToken ct = default) => Task.CompletedTask;

        public Task RecordPermissionApprovalAsync(ModulePermissionApprovalRecord record, InstallAuditEntry entry, CancellationToken ct = default)
        {
            Approvals.Add(record);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<ModulePermissionApprovalRecord>> ListPermissionApprovalsAsync(string moduleId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ModulePermissionApprovalRecord>>([.. Approvals.Where(a => a.ModuleId == moduleId)]);
    }
}
