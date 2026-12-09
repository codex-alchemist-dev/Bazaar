using System.Security.Cryptography;
using Bazaar.Server.Playtest.Vms;

namespace Bazaar.Server.Playtest.Vms.Tests;

public sealed class DirectoryPlaytestBuildSourceTests : IDisposable
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-pt-" + Guid.NewGuid().ToString("N"));

    public DirectoryPlaytestBuildSourceTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "b1", "scripts"));
        File.WriteAllText(Path.Combine(_root, "b1", "project.godot"), "p");
        File.WriteAllText(Path.Combine(_root, "b1", "scripts", "a.gd"), "abc");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task Lists_every_file_sorted_with_its_sha256()
    {
        var files = await new DirectoryPlaytestBuildSource(_root).ListAsync("b1", _ct);

        Assert.Equal(["project.godot", "scripts/a.gd"], files.Select(f => f.RelativePath));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("abc"u8.ToArray())), files[1].Sha256);
    }

    [Fact]
    public async Task Opens_a_listed_file_as_a_seekable_stream()
    {
        await using var stream = await new DirectoryPlaytestBuildSource(_root).OpenReadAsync("b1", "scripts/a.gd", _ct);

        Assert.True(stream.CanSeek);
        Assert.Equal(3, stream.Length);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../b1")]
    [InlineData("a/b")]
    [InlineData("")]
    [InlineData("bad name")]
    public async Task A_build_ref_that_is_not_a_plain_name_is_refused(string buildRef)
    {
        var source = new DirectoryPlaytestBuildSource(_root);

        await Assert.ThrowsAsync<ArgumentException>(() => source.ListAsync(buildRef, _ct));
    }

    [Fact]
    public async Task An_unknown_build_and_an_unsafe_path_are_refused()
    {
        var source = new DirectoryPlaytestBuildSource(_root);

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => source.ListAsync("nope", _ct));
        await Assert.ThrowsAsync<ArgumentException>(() => source.OpenReadAsync("b1", "../b1/project.godot", _ct));
        await Assert.ThrowsAsync<FileNotFoundException>(() => source.OpenReadAsync("b1", "missing.gd", _ct));
    }

    [Fact]
    public async Task Symlinks_are_neither_listed_nor_opened()
    {
        File.WriteAllText(Path.Combine(_root, "secret.txt"), "s");
        File.CreateSymbolicLink(Path.Combine(_root, "b1", "link.txt"), Path.Combine(_root, "secret.txt"));
        Directory.CreateSymbolicLink(Path.Combine(_root, "b1", "dirlink"), _root);
        var source = new DirectoryPlaytestBuildSource(_root);

        var files = await source.ListAsync("b1", _ct);

        Assert.DoesNotContain(files, f => f.RelativePath.Contains("link", StringComparison.Ordinal) || f.RelativePath.Contains("secret", StringComparison.Ordinal));
        await Assert.ThrowsAsync<FileNotFoundException>(() => source.OpenReadAsync("b1", "link.txt", _ct));
        await Assert.ThrowsAsync<FileNotFoundException>(() => source.OpenReadAsync("b1", "dirlink/secret.txt", _ct));
    }

    [Fact]
    public async Task A_tree_over_the_file_cap_is_refused_not_cut()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => new DirectoryPlaytestBuildSource(_root, maxFiles: 1).ListAsync("b1", _ct));
    }
}
