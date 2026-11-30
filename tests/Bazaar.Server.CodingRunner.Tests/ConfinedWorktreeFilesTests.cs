using Bazaar.Server.CodingRunner;

namespace Bazaar.Server.CodingRunner.Tests;

public sealed class ConfinedWorktreeFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "confined-" + Guid.NewGuid().ToString("N"));

    public ConfinedWorktreeFilesTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        File.WriteAllText(Path.Combine(_root, "src", "a.cs"), "class A {}");
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        File.WriteAllText(Path.Combine(_root, ".git", "HEAD"), "ref");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Theory]
    [InlineData("src/a.cs", "src/a.cs")]
    [InlineData("src/deep/b.cs", "src/deep/b.cs")]
    public void PlainPathAcceptsOnlyTheCanonicalForm(string path, string expected) =>
        Assert.Equal(expected, ConfinedWorktreeFiles.PlainPath(path));

    [Theory]
    [InlineData("src\\a.cs")]
    [InlineData("../outside")]
    [InlineData("/etc/passwd")]
    [InlineData(".git/HEAD")]
    [InlineData("C:/x")]
    [InlineData("CON")]
    [InlineData("src/trailing.")]
    [InlineData("./src//a.cs")]
    [InlineData("a/./b")]
    [InlineData("a//b")]
    [InlineData("a/")]
    [InlineData("")]
    public void PlainPathRefusesWhatTheHostViewRefuses(string path) =>
        Assert.Null(ConfinedWorktreeFiles.PlainPath(path));

    [Fact]
    public async Task ReadsAFileInsideTheRootAndListsWithoutTheGitFolder()
    {
        var files = new ConfinedWorktreeFiles(_root);
        var read = await files.ReadAsync("src/a.cs", CancellationToken.None);
        Assert.NotNull(read);
        Assert.Equal("class A {}", System.Text.Encoding.UTF8.GetString(read.Content));

        var listed = await files.ListAsync(string.Empty, CancellationToken.None);
        Assert.Contains("src/a.cs", listed);
        Assert.DoesNotContain(listed, p => p.StartsWith(".git", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RefusesAPathThatIsNotPlain()
    {
        var files = new ConfinedWorktreeFiles(_root);
        await Assert.ThrowsAsync<ArgumentException>(() => files.ReadAsync("../outside", CancellationToken.None));
        Assert.Null(await files.ResolveRealPathAsync(".git/HEAD", CancellationToken.None));
    }
}
