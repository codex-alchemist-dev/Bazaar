using System.Text.Json;
using Cdax.Kodo.Sentinel;

namespace Bazaar.Kodo.Sentinel.Tests;

public sealed class OutputsAndOptionsTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void The_status_file_is_written_in_the_data_directory_and_replaced_whole()
    {
        var file = new FileSentinelStatusFile(_dir.Combine("data"));

        file.Replace("one"u8.ToArray());
        file.Replace("two"u8.ToArray());

        string path = _dir.Combine("data", SentinelLayout.StatusFileName);
        Assert.Equal("two", File.ReadAllText(path));
        Assert.Single(Directory.EnumerateFiles(_dir.Combine("data")));
    }

    [Fact]
    public void The_journal_appends_one_json_object_per_line()
    {
        var journal = new JsonLinesSentinelJournal(_dir.Path);
        var at = new DateTimeOffset(2026, 11, 30, 5, 0, 0, TimeSpan.Zero);

        journal.Append(new SentinelJournalEvent(at, SentinelJournalEvent.RollbackKind, "slot-b", "slot-a", "probation_failed", null));
        journal.Append(new SentinelJournalEvent(at, "sentinel.crash_loop", "slot-a", null, "crash_loop", "five starts"));

        string[] lines = File.ReadAllLines(_dir.Combine(JsonLinesSentinelJournal.FileName));
        Assert.Equal(2, lines.Length);
        using JsonDocument first = JsonDocument.Parse(lines[0]);
        Assert.Equal("sentinel.rollback", first.RootElement.GetProperty("kind").GetString());
        Assert.Equal("slot-a", first.RootElement.GetProperty("toSlot").GetString());
        using JsonDocument second = JsonDocument.Parse(lines[1]);
        Assert.Equal("five starts", second.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public void Options_need_both_directories_a_trust_root_and_a_slot_relative_entry_point()
    {
        var good = new SentinelOptions { RuntimeRoot = _dir.Combine("rt"), DataRoot = _dir.Combine("data"), TrustedKeysFile = _dir.Combine("keys.json") };
        Assert.Null(good.Validate());

        Assert.Contains("RuntimeRoot", new SentinelOptions { DataRoot = "d", TrustedKeysFile = "k" }.Validate());
        Assert.Contains("DataRoot", new SentinelOptions { RuntimeRoot = "r", TrustedKeysFile = "k" }.Validate());
        Assert.Contains("TrustedKeysFile", new SentinelOptions { RuntimeRoot = "r", DataRoot = "d" }.Validate());
        Assert.Contains("must not be the runtime root", new SentinelOptions { RuntimeRoot = "r", DataRoot = "r", TrustedKeysFile = "k" }.Validate());
        Assert.Contains("relative path", new SentinelOptions { RuntimeRoot = "r", DataRoot = "d", TrustedKeysFile = "k", KodoEntryPoint = "../kodo" }.Validate());
        Assert.NotNull(new SentinelOptions { RuntimeRoot = "r", DataRoot = "d", TrustedKeysFile = "k", CrashLoopStarts = 1 }.Validate());
    }

    [Fact]
    public void The_manifest_names_the_process_and_shares_only_the_verifier_and_switcher_namespaces()
    {
        Assert.Equal("Bazaar.Kodo.Sentinel", SentinelManifest.ProcessName);
        Assert.Equal(["Cdax.Kodo.Runtime", "Cdax.Kodo.Sentinel"], SentinelManifest.SharedKodoNamespaces);
        Assert.NotEmpty(SentinelManifest.Responsibilities);
    }
}
