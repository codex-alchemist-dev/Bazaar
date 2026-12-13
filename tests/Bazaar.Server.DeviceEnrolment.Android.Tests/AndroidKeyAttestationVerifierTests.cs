using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shape = Bazaar.Server.DeviceEnrolment.Android.Tests.AttestationChain.Shape;

namespace Bazaar.Server.DeviceEnrolment.Android.Tests;

public sealed class AndroidKeyAttestationVerifierTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ApprovalKeyAttestationResult> Run(AttestationChain chain, DeviceClass deviceClass = DeviceClass.Android, byte[]? spki = null, bool roots = true, AndroidAttestationOptions? options = null, IReadOnlyList<byte[]>? list = null)
    {
        IReadOnlyList<X509Certificate2> trust = roots ? [chain.Root] : [];
        return await new AndroidKeyAttestationVerifier(trust, options).VerifyAsync(deviceClass, spki ?? chain.ApprovalSpki, list ?? chain.Chain, Ct);
    }

    [Fact]
    public async Task A_hardware_key_that_needs_a_fingerprint_every_time_is_verified_for_per_use_auth()
    {
        using var chain = AttestationChain.Build();
        Assert.Equal(new ApprovalKeyAttestationResult(true, true, true), await Run(chain));
    }

    [Fact]
    public async Task A_face_authenticator_and_a_strongbox_key_also_pass()
    {
        using var chain = AttestationChain.Build(new Shape(AttestationLevel: 2, KeyMintLevel: 2, AuthType: 8));
        Assert.Equal(new ApprovalKeyAttestationResult(true, true, true), await Run(chain));
    }

    [Fact]
    public async Task A_software_only_key_is_refused()
    {
        using var chain = AttestationChain.Build(new Shape(AttestationLevel: 0, KeyMintLevel: 0));
        Assert.False((await Run(chain)).Verified);
        using var half = AttestationChain.Build(new Shape(KeyMintLevel: 0));
        Assert.False((await Run(half)).Verified);
    }

    [Fact]
    public async Task A_key_that_needs_no_user_or_allows_the_device_password_verifies_but_is_not_per_use()
    {
        using var open = AttestationChain.Build(new Shape(NoAuthRequired: true, AuthType: null, Timeout: null));
        var openResult = await Run(open);
        Assert.True(openResult.Verified);
        Assert.False(openResult.UserAuthPerUse);

        using var password = AttestationChain.Build(new Shape(AuthType: 3));
        Assert.False((await Run(password)).UserAuthPerUse);

        using var timed = AttestationChain.Build(new Shape(Timeout: 30));
        Assert.False((await Run(timed)).UserAuthPerUse);
    }

    [Fact]
    public async Task An_imported_or_wrong_shaped_key_is_refused()
    {
        foreach (var shape in new[]
        {
            new Shape(Origin: 2),
            new Shape(Algorithm: 1),
            new Shape(KeySize: 384),
            new Shape(Sign: false),
            new Shape(Sha256: false),
            new Shape(Challenge: []),
        })
        {
            using var chain = AttestationChain.Build(shape);
            Assert.False((await Run(chain)).Verified);
        }
    }

    [Fact]
    public async Task An_unlocked_or_unverified_boot_is_refused_unless_the_operator_allows_it()
    {
        using var unlocked = AttestationChain.Build(new Shape(Locked: false));
        Assert.False((await Run(unlocked)).Verified);
        using var selfSigned = AttestationChain.Build(new Shape(BootState: 1));
        Assert.False((await Run(selfSigned)).Verified);
        Assert.True((await Run(unlocked, options: new AndroidAttestationOptions { RequireVerifiedBoot = false })).Verified);
    }

    [Fact]
    public async Task A_chain_that_does_not_reach_a_trusted_root_or_belongs_to_another_key_is_refused()
    {
        using var chain = AttestationChain.Build();
        using var other = AttestationChain.Build();
        Assert.False((await Run(chain, roots: false)).Verified);
        Assert.False((await new AndroidKeyAttestationVerifier([other.Root]).VerifyAsync(DeviceClass.Android, chain.ApprovalSpki, chain.Chain, Ct)).Verified);
        Assert.False((await Run(chain, spki: other.ApprovalSpki)).Verified);
        Assert.False((await Run(chain, list: [chain.Leaf])).Verified);
    }

    [Fact]
    public async Task An_expired_chain_and_a_leaf_that_is_a_ca_are_refused()
    {
        using var expired = AttestationChain.Build(notAfter: DateTimeOffset.UtcNow.AddDays(-0.5));
        Assert.False((await Run(expired)).Verified);
        using var ca = AttestationChain.Build(leafIsCa: true);
        Assert.False((await Run(ca)).Verified);
    }

    [Fact]
    public async Task Only_android_devices_are_judged_and_hostile_input_never_throws()
    {
        using var chain = AttestationChain.Build();
        Assert.False((await Run(chain, DeviceClass.Windows)).Verified);
        Assert.False((await Run(chain, DeviceClass.Linux)).Verified);
        Assert.False((await Run(chain, list: [])).Verified);
        Assert.False((await Run(chain, list: [[1, 2, 3]])).Verified);
        Assert.False((await Run(chain, list: [new byte[20_000]])).Verified);
        Assert.False((await Run(chain, spki: [])).Verified);
    }

    [Fact]
    public async Task The_component_registers_nothing_without_roots_and_routes_by_class_with_them()
    {
        var services = new ServiceCollection();
        var none = new ConfigurationBuilder().Build();
        new DeviceEnrolmentAndroidComponent().AddServices(services, none);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IApprovalKeyAttestor));

        using var chain = AttestationChain.Build();
        var directory = Path.Combine(Path.GetTempPath(), "bazaar-android-roots-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(directory, "root.der"), chain.Root.RawData, Ct);
            await File.WriteAllTextAsync(Path.Combine(directory, "notes.txt"), "not a certificate", Ct);
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [DeviceEnrolmentAndroidComponent.TrustRootsKey] = directory }).Build();
            var previous = new Previous();
            services.AddSingleton<IApprovalKeyAttestor>(previous);
            new DeviceEnrolmentAndroidComponent().AddServices(services, configuration);

            using var provider = services.BuildServiceProvider();
            var attestor = provider.GetRequiredService<IApprovalKeyAttestor>();
            Assert.True((await attestor.VerifyAsync(DeviceClass.Android, chain.ApprovalSpki, chain.Chain, Ct)).Verified);
            Assert.Equal(0, previous.Calls);
            Assert.True((await attestor.VerifyAsync(DeviceClass.Windows, [1], [[1]], Ct)).Verified);
            Assert.Equal(1, previous.Calls);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class Previous : IApprovalKeyAttestor
    {
        public int Calls { get; private set; }

        public Task<ApprovalKeyAttestationResult> VerifyAsync(DeviceClass deviceClass, byte[] approvalPublicKeySpki, IReadOnlyList<byte[]> attestation, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new ApprovalKeyAttestationResult(true, true, false));
        }
    }
}
