using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Gc.Refs;
using Cdax.Blob;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Blobs.Tests;

/// <summary>The blob store's snapshot of a <c>blob</c> attachment on gc.send: media type sniffed from the bytes, size from the store, uploader-only.</summary>
public sealed class BlobRefSnapshotResolverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-blobref-" + Guid.NewGuid().ToString("N"));
    private readonly Guid _alice = Guid.NewGuid();
    private readonly Guid _bob = Guid.NewGuid();

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private ServiceProvider Build()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Http:BlobRoot"] = _root })
            .Build();
        var services = new ServiceCollection();
        services.AddBazaarBlobs();
        services.AddBazaarBlobFileSystem(config);
        return services.BuildServiceProvider();
    }

    private static async Task<string> UploadAsync(IBlobStore store, Guid owner, byte[] bytes)
    {
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var session = await store.CreateUploadAsync(owner, bytes.Length, sha, TestContext.Current.CancellationToken);
        var result = await store.AppendAsync(owner, session!.Id, 0, new MemoryStream(bytes), bytes.Length, TestContext.Current.CancellationToken);
        Assert.Equal(AppendStatus.Completed, result.Status);
        return result.Hash!;
    }

    [Fact]
    public async Task The_uploader_gets_the_sniffed_media_type_and_the_stores_size_and_the_hint_is_ignored()
    {
        await using var sp = Build();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        var hash = await UploadAsync(sp.GetRequiredService<IBlobStore>(), _alice, png);
        var resolver = sp.GetServices<IEntryRefSnapshotResolver>().Single(r => r.Kind == "blob");

        var snapshot = await resolver.ResolveAsync(hash, _alice, "text/html", TestContext.Current.CancellationToken);

        Assert.Equal("""{"mediaType":"image/png","size":11}""", snapshot);
    }

    [Fact]
    public async Task Someone_who_did_not_upload_it_or_an_unknown_or_malformed_hash_gets_null()
    {
        await using var sp = Build();
        var hash = await UploadAsync(sp.GetRequiredService<IBlobStore>(), _alice, [1, 2, 3]);
        var resolver = sp.GetServices<IEntryRefSnapshotResolver>().Single(r => r.Kind == "blob");
        var ct = TestContext.Current.CancellationToken;

        Assert.Null(await resolver.ResolveAsync(hash, _bob, null, ct));
        Assert.Null(await resolver.ResolveAsync(new string('0', 64), _alice, null, ct));
        Assert.Null(await resolver.ResolveAsync("not-a-hash", _alice, null, ct));
    }

    [Fact]
    public void Sniff_names_the_common_types_and_falls_back_to_octet_stream()
    {
        Assert.Equal("image/jpeg", BlobRefSnapshotResolver.Sniff([0xFF, 0xD8, 0xFF, 0xE0], true));
        Assert.Equal("image/gif", BlobRefSnapshotResolver.Sniff("GIF89a...."u8, true));
        Assert.Equal("image/gif", BlobRefSnapshotResolver.Sniff("GIF87a...."u8, true));
        Assert.Equal("image/webp", BlobRefSnapshotResolver.Sniff("RIFF\0\0\0\0WEBPVP8 "u8, true));
        Assert.Equal("application/pdf", BlobRefSnapshotResolver.Sniff("%PDF-1.7"u8, true));
        Assert.Equal("text/plain", BlobRefSnapshotResolver.Sniff("plain é text\n"u8.ToArray(), true));
        Assert.Equal("application/octet-stream", BlobRefSnapshotResolver.Sniff([0x00, 0x01, 0x02], true));
        Assert.Equal("application/octet-stream", BlobRefSnapshotResolver.Sniff("text\0with nul"u8, true));
        Assert.Equal("application/octet-stream", BlobRefSnapshotResolver.Sniff([0xC3, 0x28], true));
        Assert.Equal("application/octet-stream", BlobRefSnapshotResolver.Sniff([], true));
    }

    [Fact]
    public void A_character_cut_at_the_end_of_a_longer_blob_is_still_text()
    {
        var cut = Encoding.UTF8.GetBytes("abé").AsSpan(0, 3).ToArray();

        Assert.Equal("text/plain", BlobRefSnapshotResolver.Sniff(cut, complete: false));
        Assert.Equal("application/octet-stream", BlobRefSnapshotResolver.Sniff(cut, complete: true));
    }

    [Theory]
    [InlineData("report.pdf", "report.pdf")]
    [InlineData("C:\\Users\\me\\shot.png", "shot.png")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("a\nb\tc.txt", "abc.txt")]
    [InlineData("dir/", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void CleanName_keeps_only_a_plain_display_name(string? raw, string? expected) =>
        Assert.Equal(expected, BlobRefSnapshotResolver.CleanName(raw));

    [Fact]
    public void CleanName_cuts_a_long_name() =>
        Assert.Equal(BlobRefSnapshotResolver.MaxNameChars, BlobRefSnapshotResolver.CleanName(new string('n', 500))!.Length);
}
