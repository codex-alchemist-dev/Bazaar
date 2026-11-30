using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.StatusIncidents.Sink.FileSystem.Tests;

public sealed class FileSystemSinkTests : IDisposable
{
    private static readonly CancellationToken _ct = CancellationToken.None;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "status-sink-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static SnapshotFile File(string path, string text) =>
        new(path, Encoding.UTF8.GetBytes(text), "text/plain", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))));

    private static SnapshotBundle Bundle(params SnapshotFile[] files) =>
        new(Guid.NewGuid().ToString("D"), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, files);

    [Fact]
    public void Manifest_is_an_optional_provider_of_status_incidents()
    {
        var m = FileSystemSinkComponent.ManifestDefinition;

        Assert.Equal("status-sink-filesystem", m.Id);
        Assert.Equal(ComponentKind.Provider, m.Kind);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["status-incidents"], m.DependsOn);
    }

    [Fact]
    public void Enabling_the_sink_needs_owner_approval()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("true");

        var result = FileSystemSinkComponent.Enabled.Evaluate(new SettingActor(Cdax.Core.Principal.System("setup.plan"), SettingRole.Operator), doc.RootElement);

        Assert.Equal("statusincidents.sink.filesystem.enabled", FileSystemSinkComponent.Enabled.Name);
        Assert.Equal(SettingWriteOutcome.PendingApproval, result.Outcome);
        Assert.False(FileSystemSinkComponent.Enabled.Default);
    }

    [Fact]
    public async Task It_writes_every_file_with_the_index_last_and_leaves_no_temp_files()
    {
        var sink = new FileSystemStatusSink(_dir);
        var bundle = Bundle(File("index.html", "<html>"), File("status.json", "{}"), File("history/2026-12.json", "[]"));

        var result = await sink.PublishAsync(bundle, _ct);

        Assert.True(result.Succeeded);
        Assert.Equal(3, result.FilesWritten);
        Assert.Equal("<html>", await System.IO.File.ReadAllTextAsync(Path.Combine(_dir, "index.html"), _ct));
        Assert.Equal("[]", await System.IO.File.ReadAllTextAsync(Path.Combine(_dir, "history", "2026-12.json"), _ct));
        Assert.DoesNotContain(Directory.GetFiles(_dir, "*", SearchOption.AllDirectories), f => f.Contains(".tmp-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_second_publish_of_the_same_bundle_skips_every_file()
    {
        var sink = new FileSystemStatusSink(_dir);
        var bundle = Bundle(File("index.html", "<html>"), File("status.json", "{}"));
        _ = await sink.PublishAsync(bundle, _ct);

        var again = await sink.PublishAsync(bundle, _ct);

        Assert.True(again.Succeeded);
        Assert.Equal(0, again.FilesWritten);
        Assert.Equal(2, again.FilesSkipped);
    }

    [Fact]
    public async Task Only_changed_files_are_rewritten()
    {
        var sink = new FileSystemStatusSink(_dir);
        _ = await sink.PublishAsync(Bundle(File("index.html", "v1"), File("status.css", "css")), _ct);

        var next = await sink.PublishAsync(Bundle(File("index.html", "v2"), File("status.css", "css")), _ct);

        Assert.Equal(1, next.FilesWritten);
        Assert.Equal(1, next.FilesSkipped);
        Assert.Equal("v2", await System.IO.File.ReadAllTextAsync(Path.Combine(_dir, "index.html"), _ct));
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("a/../../escape.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("a\\b.txt")]
    [InlineData("./x.txt")]
    [InlineData("")]
    public async Task A_path_that_could_escape_the_directory_is_refused_and_nothing_is_written(string path)
    {
        var sink = new FileSystemStatusSink(_dir);

        var result = await sink.PublishAsync(Bundle(File("index.html", "ok"), File(path, "x")), _ct);

        Assert.False(result.Succeeded);
        Assert.Equal("bad-path", result.ErrorCode);
        Assert.False(System.IO.File.Exists(Path.Combine(_dir, "index.html")));
    }

    [Fact]
    public async Task An_unwritable_destination_returns_a_code_not_an_exception()
    {
        var blocker = Path.Combine(Path.GetTempPath(), "status-blocker-" + Guid.NewGuid().ToString("N"));
        await System.IO.File.WriteAllTextAsync(blocker, "a file where a directory should be", _ct);
        try
        {
            var sink = new FileSystemStatusSink(Path.Combine(blocker, "sub"));

            var publish = await sink.PublishAsync(Bundle(File("index.html", "x")), _ct);
            var probe = await sink.ProbeAsync(_ct);

            Assert.False(publish.Succeeded);
            Assert.Equal("io-error", publish.ErrorCode);
            Assert.False(probe.Ok);
        }
        finally
        {
            System.IO.File.Delete(blocker);
        }
    }

    [Fact]
    public async Task Probe_writes_nothing_that_stays()
    {
        var sink = new FileSystemStatusSink(_dir);

        var probe = await sink.ProbeAsync(_ct);

        Assert.True(probe.Ok);
        Assert.Empty(Directory.GetFiles(_dir));
        Assert.False(sink.Capabilities.RetainsHistory);
    }

    [Fact]
    public void The_sink_is_registered_only_when_a_directory_is_configured()
    {
        var without = new ServiceCollection();
        new FileSystemSinkComponent().AddServices(without, new ConfigurationBuilder().Build());
        var with = new ServiceCollection();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [FileSystemSinkComponent.DirectoryKey] = _dir }).Build();
        new FileSystemSinkComponent().AddServices(with, config);

        using var p1 = without.BuildServiceProvider();
        using var p2 = with.BuildServiceProvider();

        Assert.Empty(p1.GetServices<IStatusSink>());
        Assert.Equal("filesystem", Assert.Single(p2.GetServices<IStatusSink>()).Id);
    }
}
