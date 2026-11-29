using System.Security.Cryptography;
using System.Text;
using Module.Portability;

namespace Module.Portability.Tests;

public sealed class PortableCoreTests
{
    [Fact]
    public async Task Hasher_returns_the_sha256_and_byte_count_of_the_stream()
    {
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("abc"));

        var file = await ExportedFileHasher.HashAsync("notes/a.md", stream, CancellationToken.None);

        Assert.Equal("notes/a.md", file.Path);
        Assert.Equal(3, file.Bytes);
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", file.Sha256);
    }

    [Fact]
    public void Default_limits_match_the_documented_values()
    {
        var limits = ImportLimits.Default;

        Assert.Equal(ImportLimits.DefaultMaxArchiveEntries, limits.MaxArchiveEntries);
        Assert.Equal(ImportLimits.DefaultMaxNestingDepth, limits.MaxNestingDepth);
        Assert.Equal(ImportLimits.DefaultMaxExpandedBytes, limits.MaxExpandedBytes);
    }

    [Fact]
    public void Xml_nested_past_the_limit_is_refused()
    {
        var limits = new ImportLimits(maxNestingDepth: 5);
        var deep = Repeat("<a>", 20) + Repeat("</a>", 20);

        Assert.Throws<ImportLimitException>(() => ArchiveGuard.CheckXmlDepth(Encoding.UTF8.GetBytes(deep), limits));
    }

    [Fact]
    public void Shallow_xml_passes_the_depth_check()
    {
        var limits = new ImportLimits(maxNestingDepth: 5);
        var shallow = "<a><b>text</b></a>";

        ArchiveGuard.CheckXmlDepth(Encoding.UTF8.GetBytes(shallow), limits);
    }

    [Fact]
    public void Scanner_flags_an_api_key_in_the_body_and_redacts_it()
    {
        const string key = "sk-ant-api03-abcdefghijklmnop";
        var record = new SourceRecord("k1", "note", "Plain title", "line one\nkey " + key, new Dictionary<string, string>());

        var findings = ImportSecretScanner.Scan(record);
        var redacted = ImportSecretScanner.Redact("key " + key);

        Assert.Contains(findings, f => f.RuleId == "anthropic-api-key" && f.Field == SecretField.Body && f.Line == 2);
        Assert.DoesNotContain(key, redacted, StringComparison.Ordinal);
        Assert.Contains("REDACTED", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Scanner_finds_nothing_in_plain_text()
    {
        var record = new SourceRecord("k2", "note", "Meeting notes", "Agreed to ship on Friday.", new Dictionary<string, string>());

        Assert.Empty(ImportSecretScanner.Scan(record));
    }

    [Fact]
    public void Existing_objects_collide_on_kind_and_title()
    {
        var incoming = new SourceRecord("k3", "note", "Roadmap", "body", new Dictionary<string, string>());
        var preview = new ImportPreview([incoming], []);
        var existing = new[]
        {
            new ExistingObject("note", "Roadmap", "obj-1", "v7"),
            new ExistingObject("note", "Other", "obj-2", "v1"),
        };

        var collisions = ExistingCollisions.Find(preview, existing);

        var only = Assert.Single(collisions);
        Assert.Equal("obj-1", only.Existing.ObjectId);
        Assert.Equal("k3", only.Incoming.SourceKey);
    }

    [Fact]
    public void Import_limit_exception_keeps_its_message()
    {
        var error = new ImportLimitException("too many entries");

        Assert.Equal("too many entries", error.Message);
    }

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));
}
