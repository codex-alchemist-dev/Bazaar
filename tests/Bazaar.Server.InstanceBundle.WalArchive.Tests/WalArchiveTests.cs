namespace Bazaar.Server.InstanceBundle.WalArchive.Tests;

public sealed class WalArchiveTests : IDisposable
{
    private const string _segment = "000000010000000000000003";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-wal-archive-" + Guid.NewGuid().ToString("N"));

    public WalArchiveTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Source(string content = "wal bytes")
    {
        var path = Path.Combine(_root, "pg_wal_" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, content);
        return path;
    }

    private static async Task<(int Code, string Text)> Run(params string[] args)
    {
        var output = new StringWriter();
        var code = await WalArchiveModule.RunAsync(args, output, TestContext.Current.CancellationToken);
        return (code, output.ToString());
    }

    [Fact]
    public async Task Archives_a_segment_and_a_retry_of_the_same_bytes_succeeds()
    {
        var to = Path.Combine(_root, "archive");
        var source = Source();

        Assert.Equal(0, (await Run("--source", source, "--name", _segment, "--to", to)).Code);
        Assert.Equal(0, (await Run("--source", source, "--name", _segment, "--to", to)).Code);

        Assert.Equal("wal bytes", await File.ReadAllTextAsync(Path.Combine(to, _segment), TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateFiles(to, "*.partial-*"));
    }

    [Fact]
    public async Task Refuses_to_overwrite_a_segment_with_different_bytes()
    {
        var to = Path.Combine(_root, "archive");
        Assert.Equal(0, (await Run("--source", Source("one"), "--name", _segment, "--to", to)).Code);

        var (code, text) = await Run("--source", Source("two"), "--name", _segment, "--to", to);

        Assert.Equal(1, code);
        Assert.Contains("different content", text, StringComparison.Ordinal);
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(to, _segment), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_missing_source_or_an_empty_one_fails_so_postgres_keeps_the_segment()
    {
        var to = Path.Combine(_root, "archive");

        Assert.Equal(1, (await Run("--source", Path.Combine(_root, "nope"), "--name", _segment, "--to", to)).Code);
        Assert.Equal(1, (await Run("--source", Source(string.Empty), "--name", _segment, "--to", to)).Code);
        Assert.Equal(1, (await Run("--source", Source(), "--name", "../escape", "--to", to)).Code);
    }

    [Fact]
    public async Task Bad_usage_exits_64()
    {
        Assert.Equal(64, (await Run()).Code);
        Assert.Equal(64, (await Run("--source", "a", "--to", "b")).Code);
        Assert.Equal(64, (await Run("status")).Code);
    }

    [Fact]
    public async Task Status_counts_finished_segments_and_names_the_newest()
    {
        var to = Path.Combine(_root, "archive");
        Assert.Equal(0, (await Run("--source", Source(), "--name", "000000010000000000000001", "--to", to)).Code);
        Assert.Equal(0, (await Run("--source", Source("b"), "--name", _segment, "--to", to)).Code);
        await File.WriteAllTextAsync(Path.Combine(to, "000000010000000000000009.partial-x"), "x", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(to, "00000002.history"), "x", TestContext.Current.CancellationToken);

        var (code, text) = await Run("status", "--to", to);

        Assert.Equal(0, code);
        Assert.Contains("2 segments; newest " + _segment, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_of_a_missing_folder_is_empty_not_an_error()
    {
        var (code, text) = await Run("status", "--to", Path.Combine(_root, "none"));

        Assert.Equal(0, code);
        Assert.Contains("0 segments; newest none", text, StringComparison.Ordinal);
    }
}
