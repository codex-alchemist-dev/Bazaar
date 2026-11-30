using System.Security.Cryptography;
using System.Text;
using Cdax.Kodo.Runtime;
using Cdax.Kodo.Sentinel;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Kodo.Sentinel.Tests;

/// <summary>The run loop over a real directory store, a real signature check and a fake process runner.</summary>
public sealed class SentinelWorkerTests : IDisposable
{
    private const string _keyId = "release-test";
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 5, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _dir = new();
    private readonly RSA _key = RSA.Create(2048);
    private readonly FakeTimeProvider _clock = new(_now);

    public void Dispose()
    {
        _key.Dispose();
        _dir.Dispose();
    }

    private string Runtime => _dir.Combine("rt");

    private string Data => _dir.Combine("data");

    private string Sign(ReadOnlySpan<byte> message) => Convert.ToBase64String(_key.SignData(message.ToArray(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

    // Writes a signed slot and returns the pointer that selects it.
    private byte[] InstallSlot(string slotId)
    {
        string dir = Path.Combine(Runtime, slotId);
        Directory.CreateDirectory(dir);
        byte[] binary = Encoding.UTF8.GetBytes("binary-" + slotId);
        File.WriteAllBytes(Path.Combine(dir, "kodo"), binary);
        var manifest = new RuntimeManifest("0.1.0", slotId, "build-1", [new RuntimeFileEntry("kodo", RuntimeManifestCodec.Sha256Hex(binary), binary.Length)]);
        byte[] envelope = RuntimeManifestCodec.EncodeEnvelope(new SignedRuntimeManifest(manifest, _keyId, Sign(RuntimeManifestCodec.CanonicalizeManifest(manifest))));
        File.WriteAllBytes(Path.Combine(dir, SentinelLayout.ManifestFileName), envelope);
        var body = new SlotPointerBody(slotId, RuntimeManifestCodec.Sha256Hex(envelope));
        return RuntimeManifestCodec.EncodePointer(new SlotPointer(body.SlotId, body.ManifestSha256, _keyId, Sign(RuntimeManifestCodec.CanonicalizePointerBody(body))));
    }

    private sealed class ScriptedRunner(FakeTimeProvider clock, Func<string, int, TimeSpan> script) : IKodoRunner
    {
        public List<string> Slots { get; } = [];

        public Task<KodoRunResult> RunUntilExitAsync(string slotId, CancellationToken cancellationToken)
        {
            Slots.Add(slotId);
            clock.Advance(script(slotId, Slots.Count));
            return Task.FromResult(new KodoRunResult(true, 1));
        }
    }

    private sealed class NullLauncher : IKodoProcessLauncher
    {
        public Task<KodoRunOutcome> RunProbationAsync(string slotId, TimeSpan window, CancellationToken cancellationToken) =>
            Task.FromResult(new KodoRunOutcome(KodoRunKind.SurvivedWindow, null));
    }

    private (SentinelWorker Worker, ScriptedRunner Runner, FileSentinelStatusFile Status) Build(Func<string, int, TimeSpan> script)
    {
        var trust = new RuntimeTrustRoot([new TrustedKey(_keyId, RsaPkcs1Sha256Verifier.AlgorithmName, _key.ExportSubjectPublicKeyInfo(), _now.AddYears(-1), _now.AddYears(1))]);
        var status = new FileSentinelStatusFile(Data);
        var journal = new JsonLinesSentinelJournal(Data);
        var switcher = new SlotSwitcher(
            new DirectorySentinelFileStore(Runtime),
            new RuntimeSignatureChecker(trust),
            new NullLauncher(),
            journal,
            status,
            new RestartBackoff(RestartBackoff.DefaultScheduleSeconds, RestartBackoff.DefaultStablePeriod),
            _clock);
        var runner = new ScriptedRunner(_clock, script);
        var worker = new SentinelWorker(switcher, runner, new CrashLoopDetector(5, TimeSpan.FromMinutes(10), _clock), status, journal, _clock, NullLogger<SentinelWorker>.Instance);
        return (worker, runner, status);
    }

    private string StatusText() => File.ReadAllText(Path.Combine(Data, SentinelLayout.StatusFileName));

    [Fact]
    public async Task A_sealed_sentinel_never_starts_Kodo_and_says_so_in_the_status_file()
    {
        Directory.CreateDirectory(Runtime);
        (SentinelWorker worker, ScriptedRunner runner, _) = Build((_, _) => TimeSpan.Zero);

        await RunBrieflyAsync(worker);

        Assert.Empty(runner.Slots);
        Assert.Contains("\"phase\":\"sealed\"", StatusText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_verified_active_slot_is_started_and_restarted_after_each_exit_until_the_loop_trips()
    {
        Directory.CreateDirectory(Runtime);
        File.WriteAllBytes(Path.Combine(Runtime, RuntimeLayout.PointerFileName), InstallSlot("slot-a"));
        File.WriteAllBytes(Path.Combine(Runtime, RuntimeLayout.PreviousPointerFileName), InstallSlot("slot-b"));
        (SentinelWorker worker, ScriptedRunner runner, _) = Build((_, _) => TimeSpan.FromSeconds(1));

        await RunBrieflyAsync(worker);

        // Each exit is followed by the backoff delay, which the fake clock advances, so five starts land inside ten minutes.
        Assert.Equal(["slot-a", "slot-a", "slot-a", "slot-a"], runner.Slots);
        string status = StatusText();
        Assert.Contains("\"phase\":\"failing\"", status, StringComparison.Ordinal);
        Assert.Contains("\"cause\":\"crash_loop\"", status, StringComparison.Ordinal);
        Assert.Contains("sentinel.crash_loop", File.ReadAllText(Path.Combine(Data, JsonLinesSentinelJournal.FileName)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_slot_that_was_tampered_with_does_not_start_and_the_verified_previous_slot_takes_over()
    {
        Directory.CreateDirectory(Runtime);
        File.WriteAllBytes(Path.Combine(Runtime, RuntimeLayout.PointerFileName), InstallSlot("slot-a"));
        File.WriteAllBytes(Path.Combine(Runtime, RuntimeLayout.PreviousPointerFileName), InstallSlot("slot-b"));
        File.WriteAllText(Path.Combine(Runtime, "slot-a", "kodo"), "tampered");
        (SentinelWorker worker, ScriptedRunner runner, _) = Build((_, _) => TimeSpan.FromMinutes(20));

        await RunBrieflyAsync(worker);

        Assert.All(runner.Slots, slot => Assert.Equal("slot-b", slot));
        Assert.Contains("sentinel.rollback", File.ReadAllText(Path.Combine(Data, JsonLinesSentinelJournal.FileName)), StringComparison.Ordinal);
    }

    // Starts the worker and drives the fake clock until the work loop is idle or a short real time passes.
    private async Task RunBrieflyAsync(SentinelWorker worker)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await worker.StartAsync(cts.Token);
        for (var i = 0; i < 400 && !worker.ExecuteTask!.IsCompleted; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(30));
            await Task.Delay(5, cts.Token);
            if (i > 40)
            {
                break;
            }
        }

        await worker.StopAsync(CancellationToken.None);
    }
}
