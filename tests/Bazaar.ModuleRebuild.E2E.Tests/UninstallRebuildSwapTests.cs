using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.InstalledModules;
using Bazaar.Kodo.Sentinel;
using Bazaar.ModuleRebuild.Kodo;
using Cdax.Core;
using Cdax.Identity.Signing;
using Cdax.Kodo.Runtime;
using Cdax.Kodo.Sentinel;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Bazaar.ModuleRebuild.E2E.Tests;

/// <summary>
/// The owner turns an optional module off and the server rebuilds, swaps through Kodo's A/B slots and keeps the data. Everything here is the
/// real code on temp folders (install-set file, runner, slot stager and writer, sentinel command watcher, slot switcher, status file); only
/// the build (a few bytes), the process launcher (probation) and the signing key service (a real ECDSA P-256 key behind Identity's interface) are stand-ins; the adapter and Kodo's real ECDSA verifier run.
/// </summary>
public sealed class UninstallRebuildSwapTests : IDisposable
{
    private const string _keyId = "identity-update";
    private readonly string _root = Directory.CreateTempSubdirectory("e2e").FullName;
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Stands in for Identity's signing service: a real ECDSA P-256 key, signatures in IEEE P1363, or a refusal.</summary>
    private sealed class FakeKeys : ISigningKeyService
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public bool Refuse { get; set; }

        public byte[] PublicKey => _key.ExportSubjectPublicKeyInfo();

        public Task<SigningResult> SignAsync(string purpose, ReadOnlyMemory<byte> data, string actor, CancellationToken ct) =>
            Refuse
                ? throw new SigningKeyException(SigningFailure.NoSuchKey)
                : Task.FromResult(new SigningResult(purpose, 1, SigningAlgorithm.EcdsaP256Sha256, _key.SignData(data.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));

        public Task<SigningKeyInfo> CreateAsync(string purpose, SigningAlgorithm algorithm, string actor, CancellationToken ct) => throw new NotSupportedException();

        public Task<SigningKeyInfo> RotateAsync(string purpose, string actor, CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> VerifyAsync(string purpose, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, int? version, CancellationToken ct) => throw new NotSupportedException();

        public Task<SigningKeyInfo> GetPublicKeyAsync(string purpose, string actor, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<SigningKeyInfo>> ListAsync(string purpose, string actor, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Launcher(KodoRunKind outcome) : IKodoProcessLauncher
    {
        public List<string> Slots { get; } = [];

        public Task<KodoRunOutcome> RunProbationAsync(string slotId, TimeSpan window, CancellationToken cancellationToken)
        {
            Slots.Add(slotId);
            return Task.FromResult(new KodoRunOutcome(outcome, outcome == KodoRunKind.Exited ? 1 : null));
        }
    }

    private sealed class Stopper : IKodoStopper
    {
        public bool StopCurrent() => true;
    }

    private sealed class Jobs : IRebuildSource
    {
        public RebuildRequest? Next { get; set; }

        public (bool Ok, string? Summary)? Done { get; private set; }

        public Task<RebuildRequest?> ClaimNextAsync(CancellationToken ct = default)
        {
            var job = Next;
            Next = null;
            return Task.FromResult(job);
        }

        public Task<bool> CompleteAsync(string buildId, bool succeeded, string? summary, CancellationToken ct = default)
        {
            Done = (succeeded, summary);
            return Task.FromResult(true);
        }
    }

    private sealed class Producer(IInstalledModules installed, byte[] marker) : IServerBuildProducer
    {
        public Task<ServerBuildArtifact> BuildAsync(RebuildRequest request, CancellationToken ct = default)
        {
            var json = installed.RenderSelection(request.SelectedModuleIds, out _) ?? throw new InvalidOperationException("invalid selection");
            return Task.FromResult(new ServerBuildArtifact("0.2.0", request.BuildId, new Dictionary<string, ReadOnlyMemory<byte>>
            {
                ["installed-modules.json"] = Encoding.UTF8.GetBytes(json),
                ["server.bin"] = marker,
            }));
        }
    }

    private sealed class Clients : IClientRebuild
    {
        public int Calls { get; private set; }

        public Task<ClientRebuildResult> RebuildAsync(RebuildRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new ClientRebuildResult(true, "clients rebuilt without the module"));
        }
    }

    private sealed record Rig(
        FakeKeys Keys, IInstalledModules Installed, InstalledModulesFile File, string RuntimeRoot, string DataRoot, Jobs Jobs, Clients Clients,
        ModuleRebuildRunner Runner, SentinelCommandWatcher Watcher, SlotSwitcher Switcher, Launcher Launcher);

    private async Task<Rig> BuildRigAsync(KodoRunKind probation)
    {
        var runtime = Path.Combine(_root, "runtime");
        var data = Path.Combine(_root, "data");
        Directory.CreateDirectory(runtime);
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "company.db"), "the company's data");

        // The install set: a kernel module and two optional ones, both on.
        ComponentManifest[] manifests =
        [
            new("kernel", "1.0.0", ComponentKind.Kernel, DependsOn: [], Provides: []),
            new("notes", "1.0.0", ComponentKind.Feature, DependsOn: [], Provides: [], EnabledByDefault: true),
            new("playground", "1.0.0", ComponentKind.Feature, DependsOn: [], Provides: [], EnabledByDefault: true),
        ];
        var file = new InstalledModulesFile(Path.Combine(data, InstalledModulesFile.FileName));
        var installed = new InstalledModulesService(manifests, file);

        // Slot A is the running build: staged by the same stager, then made active.
        var keys = new FakeKeys();
        var signer = new IdentityRuntimeSigner(keys, _keyId);
        var store = new DirectorySentinelFileStore(runtime);
        var writer = new DirectorySlotWriter(runtime);
        store.ReplaceRootFile(RuntimeLayout.PointerFileName, RuntimeManifestCodec.EncodePointer(new SlotPointer(RuntimeLayout.SlotB, new string('0', 64), _keyId, "x")));
        var staged0 = await new SlotStager(store, writer, signer).StageAsync(
            new SlotBuild("0.1.0", "b0", new Dictionary<string, ReadOnlyMemory<byte>> { ["server.bin"] = Encoding.UTF8.GetBytes("old"), ["installed-modules.json"] = Encoding.UTF8.GetBytes(InstalledModulesFile.Render(0, new Dictionary<string, bool>())) }),
            _ct);
        var first = staged0.Slot ?? throw new InvalidOperationException(staged0.Reason);
        Assert.Equal(RuntimeLayout.SlotA, first.TargetSlot);
        store.ReplaceRootFile(RuntimeLayout.PointerFileName, first.CandidatePointer);

        var trust = new RuntimeTrustRoot([new TrustedKey(_keyId, EcdsaP256Sha256Verifier.AlgorithmName, keys.PublicKey, DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue)]);
        var launcher = new Launcher(probation);
        var switcher = new SlotSwitcher(
            store,
            new RuntimeSignatureChecker(trust),
            launcher,
            new JsonLinesSentinelJournal(data),
            new FileSentinelStatusFile(data),
            new RestartBackoff(RestartBackoff.DefaultScheduleSeconds, RestartBackoff.DefaultStablePeriod),
            TimeProvider.System,
            new SlotSwitcherOptions(TimeSpan.FromMinutes(1)));
        await switcher.StartAsync(_ct);

        var watcher = new SentinelCommandWatcher(data, switcher.RollBackAsync, new Stopper(), new JsonLinesSentinelJournal(data), TimeProvider.System, NullLogger<SentinelCommandWatcher>.Instance, switcher.PromoteAsync);
        var apply = new SentinelSlotApply(new SlotStager(store, writer, signer), data, TimeProvider.System) { Poll = TimeSpan.FromMilliseconds(20), Timeout = TimeSpan.FromSeconds(20) };
        var jobs = new Jobs();
        var clients = new Clients();
        var runner = new ModuleRebuildRunner(jobs, new Producer(installed, Encoding.UTF8.GetBytes("new")), apply, clients);
        return new Rig(keys, installed, file, runtime, data, jobs, clients, runner, watcher, switcher, launcher);
    }

    private async Task<RebuildPass> RunWithSentinelAsync(Rig rig)
    {
        // The sentinel is a separate process in production; here its watcher is polled beside the runner.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        var pump = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await rig.Watcher.ProcessPendingAsync(stop.Token);
                await Task.Delay(20, stop.Token).ConfigureAwait(false);
            }
        }, stop.Token);
        try
        {
            return await rig.Runner.RunOnceAsync(_ct);
        }
        finally
        {
            await stop.CancelAsync();
            await pump.ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }

    [Fact]
    public async Task Uninstalling_an_optional_module_rebuilds_swaps_the_server_and_keeps_the_data()
    {
        var rig = await BuildRigAsync(KodoRunKind.SurvivedWindow);

        // The owner turns the playground off: the choice is stored, the data is not touched, a rebuild is queued.
        var change = await rig.Installed.ApplySelectionAsync("user:owner", ["kernel", "notes"], _ct);
        Assert.True(change.Committed);
        rig.Jobs.Next = new RebuildRequest("b1", change.Revision, ["kernel", "notes"]);

        var pass = await RunWithSentinelAsync(rig);

        Assert.Equal(RebuildPass.Succeeded, pass);
        Assert.Contains("server swapped", rig.Jobs.Done!.Value.Summary, StringComparison.Ordinal);
        Assert.Equal(1, rig.Clients.Calls);
        var pointer = RuntimeManifestCodec.ParsePointer(File.ReadAllBytes(Path.Combine(rig.RuntimeRoot, RuntimeLayout.PointerFileName)))!;
        Assert.Equal(RuntimeLayout.SlotB, pointer.SlotId);
        Assert.Equal(["slot-b"], rig.Launcher.Slots);
        Assert.Equal(RuntimeLayout.SlotA, RuntimeManifestCodec.ParsePointer(File.ReadAllBytes(Path.Combine(rig.RuntimeRoot, RuntimeLayout.PreviousPointerFileName)))!.SlotId);

        // The new slot starts with the owner's set; the data is untouched; the old slot is still there to roll back to.
        using var set = JsonDocument.Parse(File.ReadAllText(Path.Combine(rig.RuntimeRoot, "slot-b", "installed-modules.json")));
        Assert.False(set.RootElement.GetProperty("modules").GetProperty("playground").GetBoolean());
        Assert.Equal("the company's data", File.ReadAllText(Path.Combine(rig.DataRoot, "company.db")));
        Assert.True(File.Exists(Path.Combine(rig.RuntimeRoot, "slot-a", "server.bin")));
    }

    [Fact]
    public async Task A_new_build_that_fails_probation_is_rolled_back_and_the_clients_are_not_rebuilt()
    {
        var rig = await BuildRigAsync(KodoRunKind.Exited);
        var change = await rig.Installed.ApplySelectionAsync("user:owner", ["kernel", "notes"], _ct);
        rig.Jobs.Next = new RebuildRequest("b1", change.Revision, ["kernel", "notes"]);

        var pass = await RunWithSentinelAsync(rig);

        Assert.Equal(RebuildPass.Failed, pass);
        Assert.Equal(0, rig.Clients.Calls);
        Assert.Equal(RuntimeLayout.SlotA, RuntimeManifestCodec.ParsePointer(File.ReadAllBytes(Path.Combine(rig.RuntimeRoot, RuntimeLayout.PointerFileName)))!.SlotId);
        Assert.Equal("the company's data", File.ReadAllText(Path.Combine(rig.DataRoot, "company.db")));
    }

    [Fact]
    public async Task A_signing_key_service_that_refuses_stops_the_swap_before_anything_is_staged()
    {
        var rig = await BuildRigAsync(KodoRunKind.SurvivedWindow);
        rig.Keys.Refuse = true;
        var change = await rig.Installed.ApplySelectionAsync("user:owner", ["kernel", "notes"], _ct);
        rig.Jobs.Next = new RebuildRequest("b1", change.Revision, ["kernel", "notes"]);

        var pass = await RunWithSentinelAsync(rig);

        Assert.Equal(RebuildPass.Failed, pass);
        Assert.Contains("refused", rig.Jobs.Done!.Value.Summary, StringComparison.Ordinal);
        Assert.Equal(0, rig.Clients.Calls);
        Assert.Equal(RuntimeLayout.SlotA, RuntimeManifestCodec.ParsePointer(File.ReadAllBytes(Path.Combine(rig.RuntimeRoot, RuntimeLayout.PointerFileName)))!.SlotId);
        Assert.Empty(rig.Launcher.Slots);
    }
}
