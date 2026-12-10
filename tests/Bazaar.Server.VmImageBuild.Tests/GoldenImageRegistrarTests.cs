using Bazaar.Server.VmImageBuild.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;

namespace Bazaar.Server.VmImageBuild.Tests;

public sealed class GoldenImageRegistrarTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bazaar-seal-").FullName;
    private readonly Guid _id = Guid.NewGuid();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Seal(string sha = "")
    {
        sha = sha.Length == 0 ? new string('a', 64) : sha;
        var path = Path.Combine(_dir, _id.ToString("N") + ".seal.json");
        File.WriteAllText(path, ImageSealRecordJson.Save(new ImageSealRecord(_id, "linux", 3, sha, "0.1.1", new string('b', 64), new string('c', 64), _id.ToString("N") + ".qcow2", [], DateTimeOffset.UnixEpoch)));
        return path;
    }

    private sealed class Builder(GuestImageBuildOutcome outcome) : IGuestImageBuilder
    {
        public VmGuestOs Os => VmGuestOs.Linux;

        public Task<GuestImageBuildResult> BuildAsync(GuestImageBuildRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GuestImageBuildResult> VerifyAsync(string sealRecordPath, string expectedGuestAgentVersion, CancellationToken cancellationToken) =>
            Task.FromResult(new GuestImageBuildResult(outcome, outcome == GuestImageBuildOutcome.Verified ? "ok" : "hash differs"));
    }

    private sealed class Store(GoldenImageRecord? existing = null, bool failWrite = false) : IGoldenImageLookup, IGoldenImageWriter
    {
        public List<GoldenImageRecord> Written { get; } = [];

        public Task<GoldenImageRecord?> GetGoldenImageAsync(Guid id, CancellationToken ct = default) => Task.FromResult(existing);

        public Task<GoldenImageRecord?> GetNewestReadyGoldenImageAsync(VmOs os, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<int> CountLiveChildrenAsync(Guid imageId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task InsertGoldenImageAsync(GoldenImageRecord image, CancellationToken ct = default)
        {
            if (failWrite)
            {
                throw new InvalidOperationException("duplicate os and version");
            }

            Written.Add(image);
            return Task.CompletedTask;
        }
    }

    private static GoldenImageRegistrar Registrar(GuestImageBuildOutcome outcome, Store store) => new([new Builder(outcome)], store, store, TimeProvider.System);

    [Fact]
    public async Task A_verified_image_is_registered_ready_on_kvm()
    {
        var store = new Store();

        var result = await Registrar(GuestImageBuildOutcome.Verified, store).RegisterAsync(Seal(), TestContext.Current.CancellationToken);

        Assert.Equal(GoldenImageRegistration.Registered, result.Outcome);
        var row = Assert.Single(store.Written);
        Assert.Equal((_id, VmOs.Linux, 3, GoldenImageState.Ready, VmBackendKeys.Kvm), (row.Id, row.Os, row.Version, row.State, row.Backend));
        Assert.Equal(new string('a', 64), row.Sha256);
    }

    [Fact]
    public async Task An_image_that_does_not_verify_writes_nothing()
    {
        var store = new Store();

        var result = await Registrar(GuestImageBuildOutcome.VerificationFailed, store).RegisterAsync(Seal(), TestContext.Current.CancellationToken);

        Assert.Equal(GoldenImageRegistration.Refused, result.Outcome);
        Assert.Empty(store.Written);
    }

    [Fact]
    public async Task A_registered_image_is_left_alone_and_a_different_hash_is_refused()
    {
        var same = new GoldenImageRecord(_id, VmOs.Linux, 3, new string('a', 64), "0.1.1", GoldenImageState.Ready, DateTimeOffset.UnixEpoch);
        var again = new Store(same);
        var other = new Store(same with { Sha256 = new string('d', 64) });

        Assert.Equal(GoldenImageRegistration.AlreadyRegistered, (await Registrar(GuestImageBuildOutcome.Verified, again).RegisterAsync(Seal(), TestContext.Current.CancellationToken)).Outcome);
        Assert.Equal(GoldenImageRegistration.Refused, (await Registrar(GuestImageBuildOutcome.Verified, other).RegisterAsync(Seal(), TestContext.Current.CancellationToken)).Outcome);
        Assert.Empty(again.Written);
        Assert.Empty(other.Written);
    }

    [Fact]
    public async Task A_failed_write_and_a_bad_seal_are_refused_not_thrown()
    {
        var failing = new Store(failWrite: true);
        var bad = Path.Combine(_dir, "bad.seal.json");
        await File.WriteAllTextAsync(bad, "{ not json", TestContext.Current.CancellationToken);

        Assert.Equal(GoldenImageRegistration.Refused, (await Registrar(GuestImageBuildOutcome.Verified, failing).RegisterAsync(Seal(), TestContext.Current.CancellationToken)).Outcome);
        Assert.Equal(GoldenImageRegistration.Refused, (await Registrar(GuestImageBuildOutcome.Verified, new Store()).RegisterAsync(bad, TestContext.Current.CancellationToken)).Outcome);
    }
}
