using System.Text;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.Portability.Tests;

/// <summary>The audit export after the log moved onto Cdax.Tabula: mixed legacy and Tabula chains, on_behalf_of, hash_format.</summary>
public class AuditTabulaExportTests
{
    private static readonly DateTimeOffset _start = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    /// <summary>Rows 1..<paramref name="legacy"/> in the legacy encoding, then <paramref name="tabula"/> rows built by <see cref="AuditChain.Append"/>.</summary>
    private static AuditChainFixture BuildMixed(int legacy, int tabula, int perCheckpoint)
    {
        var fixture = AuditChainFixture.Build(legacy, perCheckpoint);
        AuditRecord? head = null;
        if (legacy > 0)
        {
            var last = fixture.Rows[^1];
            head = last.ToRecord();
        }

        for (var i = 0; i < tabula; i++)
        {
            var seq = legacy + i + 1;
            var onBehalfOf = i % 2 == 0 ? "user:owner" : null;
            head = AuditChain.Append(head, _start.AddMinutes(seq), "actor" + seq, "kind.test", "{\"n\":" + seq + "}", onBehalfOf);
            fixture.Rows.Add(AuditRow.From(head));
        }

        var total = legacy + tabula;
        var covered = fixture.Checkpoints.Count == 0 ? 0 : fixture.Checkpoints[^1].LastSeq;
        for (var first = covered + 1; first + perCheckpoint - 1 <= total; first += perCheckpoint)
        {
            fixture.AddCheckpoint(first, first + perCheckpoint - 1);
        }

        return fixture;
    }

    [Fact]
    public async Task Mixed_legacy_and_tabula_chain_exports_and_replays_valid()
    {
        var chain = BuildMixed(legacy: 4, tabula: 6, perCheckpoint: 5);

        var result = await new AuditExporter(chain, chain).ExportAsync(null, TestContext.Current.CancellationToken);

        Assert.True(result.SelfCheck.IsValid);
        Assert.Equal(10, result.SelfCheck.RowsChecked);
        Assert.Equal(2, result.SelfCheck.CheckpointsChecked);
        var entries = result.Files.Single(f => f.Path == AuditArchiveFormat.EntriesPath).Content;
        var text = Encoding.UTF8.GetString(entries);
        Assert.Contains("\"hash_format\":1", text, StringComparison.Ordinal);
        Assert.Contains("\"hash_format\":2", text, StringComparison.Ordinal);
        Assert.Contains("\"on_behalf_of\":\"user:owner\"", text, StringComparison.Ordinal);
        var verified = AuditArchiveVerifier.VerifyFiles(
            entries,
            result.Files.Single(f => f.Path == AuditArchiveFormat.CheckpointsPath).Content,
            result.Files.Single(f => f.Path == AuditArchiveFormat.ArchivePath).Content,
            chain);
        Assert.True(verified.IsValid);
    }

    [Fact]
    public void Tampered_on_behalf_of_fails_with_hash_mismatch()
    {
        var chain = BuildMixed(legacy: 2, tabula: 6, perCheckpoint: 4);
        var rows = chain.Rows.Select(r => r.Seq == 3 ? r with { OnBehalfOf = "user:mallory" } : r).ToList();

        var result = AuditChainReplay.Replay(rows, chain.Checkpoints, chain, startsAtGenesis: true);

        Assert.False(result.IsValid);
        Assert.Equal(3, result.FirstMismatch!.Seq);
        Assert.Equal(AuditReplayFailureKind.HashMismatch, result.FirstMismatch.Kind);
    }

    [Fact]
    public void Tampered_hash_format_fails_with_hash_mismatch()
    {
        var chain = BuildMixed(legacy: 2, tabula: 4, perCheckpoint: 3);
        var rows = chain.Rows.Select(r => r.Seq == 3 ? r with { HashFormat = AuditHashFormat.Legacy } : r).ToList();

        var result = AuditChainReplay.Replay(rows, chain.Checkpoints, chain, startsAtGenesis: true);

        Assert.False(result.IsValid);
        Assert.Equal(3, result.FirstMismatch!.Seq);
        Assert.Equal(AuditReplayFailureKind.HashMismatch, result.FirstMismatch.Kind);
    }

    [Fact]
    public void Unknown_hash_format_is_malformed_input()
    {
        var chain = BuildMixed(legacy: 0, tabula: 3, perCheckpoint: 3);
        var rows = chain.Rows.Select(r => r.Seq == 2 ? r with { HashFormat = 9 } : r).ToList();

        var result = AuditChainReplay.Replay(rows, chain.Checkpoints, chain, startsAtGenesis: true);

        Assert.False(result.IsValid);
        Assert.Equal(AuditReplayFailureKind.MalformedInput, result.FirstMismatch!.Kind);
    }

    [Fact]
    public void Row_line_without_hash_format_reads_as_legacy()
    {
        var chain = AuditChainFixture.Build(2, 2);
        var row = chain.Rows[0];
        var line = "{\"seq\":1,\"ts\":\"" + row.Ts.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture)
            + "\",\"actor\":\"" + row.Actor + "\",\"kind\":\"" + row.Kind + "\",\"payload\":" + System.Text.Json.JsonSerializer.Serialize(row.Payload)
            + ",\"prev_hash\":\"" + Convert.ToBase64String(row.PrevHash) + "\",\"hash\":\"" + Convert.ToBase64String(row.Hash) + "\"}\n";

        var read = AuditArchiveFormat.TryReadRows(Encoding.UTF8.GetBytes(line));

        var parsed = Assert.Single(read!);
        Assert.Equal(AuditHashFormat.Legacy, parsed.HashFormat);
        Assert.Null(parsed.OnBehalfOf);
        Assert.True(AuditHashing.RowHashMatches(parsed));
    }

    [Fact]
    public void Legacy_export_still_verifies_and_carries_hash_format_one()
    {
        var chain = AuditChainFixture.Build(6, 3);

        var replay = AuditChainReplay.Replay(chain.Rows, chain.Checkpoints, chain, startsAtGenesis: true);

        Assert.True(replay.IsValid);
        Assert.All(chain.Rows, r => Assert.Equal(AuditHashFormat.Legacy, r.HashFormat));
    }

    [Fact]
    public void Row_hash_delegates_to_the_audit_chain()
    {
        var record = AuditChain.Append(null, _start, "alice", "auth.signin", "{}", "user:bob");

        Assert.Equal(record.Hash, AuditHashing.ComputeRowHash(AuditRow.From(record)));
        Assert.Equal(AuditChain.GenesisHash, AuditHashing.GenesisHash());
    }
}
