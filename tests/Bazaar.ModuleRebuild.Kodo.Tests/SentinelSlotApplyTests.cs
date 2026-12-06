using System.Security.Cryptography;
using System.Text.Json;
using Cdax.Kodo.Runtime;
using Cdax.Kodo.Sentinel;
using Xunit;

namespace Bazaar.ModuleRebuild.Kodo.Tests;

public sealed class SentinelSlotApplyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("slot-apply").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class FileStore(string root) : ISentinelFileStore
    {
        public byte[]? ReadRootFile(string name) => File.Exists(Path.Combine(root, name)) ? File.ReadAllBytes(Path.Combine(root, name)) : null;

        public IReadOnlyDictionary<string, ReadOnlyMemory<byte>> ReadSlot(string slotId) => new Dictionary<string, ReadOnlyMemory<byte>>();

        public void ReplaceRootFile(string name, ReadOnlyMemory<byte> bytes) => File.WriteAllBytes(Path.Combine(root, name), bytes.ToArray());

        public void DeleteRootFile(string name) => File.Delete(Path.Combine(root, name));
    }

    private sealed class Signer : IRuntimeSigner
    {
        public string KeyId => "dev";

        public string Sign(ReadOnlySpan<byte> message) => Convert.ToBase64String(SHA256.HashData(message));
    }

    private SentinelSlotApply Apply(TimeSpan timeout)
    {
        var runtime = Path.Combine(_root, "runtime");
        Directory.CreateDirectory(runtime);
        File.WriteAllBytes(
            Path.Combine(runtime, RuntimeLayout.PointerFileName),
            RuntimeManifestCodec.EncodePointer(new SlotPointer(RuntimeLayout.SlotA, new string('a', 64), "dev", "x")));
        var stager = new SlotStager(new FileStore(runtime), new DirectorySlotWriter(runtime), new Signer());
        return new SentinelSlotApply(stager, Path.Combine(_root, "data"), TimeProvider.System) { Timeout = timeout, Poll = TimeSpan.FromMilliseconds(20) };
    }

    private static ServerBuildArtifact Build() =>
        new("0.1.0", "b1", new Dictionary<string, ReadOnlyMemory<byte>> { ["kodo.dll"] = new byte[] { 1, 2 }, ["installed-modules.json"] = new byte[] { 3 } });

    private void WriteStatus(string phase, string? active, string? cause = null)
    {
        Directory.CreateDirectory(Path.Combine(_root, "data"));
        File.WriteAllText(
            Path.Combine(_root, "data", SentinelSlotApply.StatusFileName),
            JsonSerializer.Serialize(new { phase, activeSlot = active, cause }));
    }

    [Fact]
    public async Task Stages_into_the_other_slot_sends_a_promote_command_and_reports_promoted_when_the_sentinel_runs_it()
    {
        var apply = Apply(TimeSpan.FromSeconds(5));
        WriteStatus(SentinelPhases.Running, RuntimeLayout.SlotB);

        var result = await apply.ApplyAsync(Build(), TestContext.Current.CancellationToken);

        Assert.True(result.Promoted);
        Assert.True(File.Exists(Path.Combine(_root, "runtime", "slot-b", "kodo.manifest.json")));
        Assert.True(File.Exists(Path.Combine(_root, "runtime", "slot-b", "installed-modules.json")));
        var command = Assert.Single(Directory.GetFiles(Path.Combine(_root, "data", SentinelSlotApply.CommandFolderName), "*.json"));
        using var doc = JsonDocument.Parse(File.ReadAllText(command));
        Assert.Equal("promote", doc.RootElement.GetProperty("control").GetString());
        Assert.NotNull(RuntimeManifestCodec.ParsePointer(Convert.FromBase64String(doc.RootElement.GetProperty("pointer").GetString()!)));
        Assert.Equal(RuntimeLayout.SlotA, RuntimeManifestCodec.ParsePointer(File.ReadAllBytes(Path.Combine(_root, "runtime", RuntimeLayout.PointerFileName)))!.SlotId);
    }

    [Fact]
    public async Task A_sealed_sentinel_is_reported_as_failed_with_its_cause()
    {
        var apply = Apply(TimeSpan.FromSeconds(5));
        WriteStatus(SentinelPhases.Sealed, null, "pointer_not_verified");

        var result = await apply.ApplyAsync(Build(), TestContext.Current.CancellationToken);

        Assert.False(result.Promoted);
        Assert.Equal(("Failed", "pointer_not_verified"), (result.Outcome, result.Reason));
    }

    [Fact]
    public async Task No_reply_in_time_is_reported_as_timed_out_and_the_active_pointer_is_untouched()
    {
        var apply = Apply(TimeSpan.FromMilliseconds(150));
        var before = File.ReadAllBytes(Path.Combine(_root, "runtime", RuntimeLayout.PointerFileName));

        var result = await apply.ApplyAsync(Build(), TestContext.Current.CancellationToken);

        Assert.Equal("TimedOut", result.Outcome);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(_root, "runtime", RuntimeLayout.PointerFileName)));
    }

    [Fact]
    public void Slot_writer_refuses_a_path_that_leaves_the_slot()
    {
        var w = new DirectorySlotWriter(Path.Combine(_root, "r"));
        w.ClearSlot("slot-b");
        Assert.Throws<InvalidDataException>(() => w.WriteSlotFile("slot-b", "../slot-a/evil", new byte[] { 1 }));
        Assert.Throws<ArgumentException>(() => w.ClearSlot("slot-c"));
    }
}
