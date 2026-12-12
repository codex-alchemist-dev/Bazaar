using System.Data.Common;
using Bazaar.Host.Subcommands;
using Bazaar.Server.Components.Backup.Processes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.InstanceBundle.Tests;

/// <summary>Instance export and the WAL-aware restore (doc 33, "Live WAL archive, offsite run and instance export" [PROPOSED]), against fake tools.</summary>
public sealed class InstanceExportTests : IDisposable
{
    private const string _switched = "000000010000000000000007";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-instance-export-" + Guid.NewGuid().ToString("N"));
    private readonly string _data;
    private readonly string _boot;
    private readonly string _archive;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 12, 18, 0, 0, TimeSpan.Zero));

    public InstanceExportTests()
    {
        _data = Path.Combine(_root, "data");
        _boot = Path.Combine(_root, "boot");
        _archive = Path.Combine(_root, "archive");
        Directory.CreateDirectory(Path.Combine(_data, "config"));
        Directory.CreateDirectory(Path.Combine(_boot, "keys"));
        Directory.CreateDirectory(_archive);
        File.WriteAllText(Path.Combine(_data, "config", "custody.json"), "{}");
        File.WriteAllText(Path.Combine(_boot, "keys", "kek.bin"), "TOP-SECRET-KEK");
        File.WriteAllText(Path.Combine(_archive, "000000010000000000000006"), "wal six");
        File.WriteAllText(Path.Combine(_archive, _switched), "wal seven");
        File.WriteAllText(Path.Combine(_archive, "00000001.history"), "history");
        File.WriteAllText(Path.Combine(_archive, "000000010000000000000008.partial-abc"), "half a copy");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private IConfiguration Configuration(string? data = null, string? boot = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Database:Mode"] = "Managed",
            ["Bazaar:Database:BundleRoot"] = Path.Combine(_root, "pgbundle"),
            ["Bazaar:Database:Port"] = "54399",
            ["Bazaar:Host:DataRoot"] = data ?? _data,
            ["Bazaar:Host:BootRoot"] = boot ?? _boot,
        }).Build();

    private async Task<(int Exit, string Output)> Run(IConfiguration configuration, FakeTools tools, params string[] args)
    {
        var output = new StringWriter();
        var exit = await InstanceBundleModule.RunAsync(args, output, configuration, new FakeDatabase(), tools, _time, TestContext.Current.CancellationToken);
        return (exit, output.ToString());
    }

    [Fact]
    public async Task Export_copies_the_finished_archive_into_the_bundle_and_lists_it_in_the_manifest()
    {
        var to = Path.Combine(_root, "export");
        var tools = new FakeTools();

        var (exit, output) = await Run(Configuration(), tools, "export", "--to", to, "--wal", _archive);

        Assert.True(exit == 0, output);
        Assert.Equal("wal seven", File.ReadAllText(Path.Combine(to, "wal", _switched)));
        Assert.True(File.Exists(Path.Combine(to, "wal", "00000001.history")));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(to, "wal"), "*.partial-*"));
        var manifest = System.Text.Json.JsonSerializer.Deserialize(File.ReadAllBytes(Path.Combine(to, "manifest.json")), InstanceBundleJsonContext.Default.InstanceBundleManifest)!;
        Assert.Contains(manifest.Files, f => f.Path == "wal/" + _switched);
        Assert.Contains("Remaining cutover steps", output, StringComparison.Ordinal);
        Assert.DoesNotContain("TOP-SECRET-KEK", string.Concat(Directory.EnumerateFiles(to, "*", SearchOption.AllDirectories).Select(File.ReadAllText)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_keeps_the_password_out_of_every_argument()
    {
        var tools = new FakeTools();

        await Run(Configuration(), tools, "export", "--to", Path.Combine(_root, "export"), "--wal", _archive);

        var psql = tools.Calls.Where(c => Path.GetFileName(c.File) == "psql").ToList();
        Assert.NotEmpty(psql);
        Assert.All(psql, c =>
        {
            Assert.Equal("drill-password", c.Environment!["PGPASSWORD"]);
            Assert.DoesNotContain(c.Arguments, a => a.Contains("drill-password", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task Export_refuses_when_the_cluster_is_not_archiving_and_leaves_no_folder()
    {
        var to = Path.Combine(_root, "export");

        var (exit, output) = await Run(Configuration(), new FakeTools { ArchiveMode = "off" }, "export", "--to", to, "--wal", _archive);

        Assert.Equal(1, exit);
        Assert.Contains("archive_mode is off", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(to));
    }

    [Fact]
    public async Task Export_gives_up_when_the_archiver_never_catches_up()
    {
        var to = Path.Combine(_root, "export");
        var (paths, _) = InstancePaths.Resolve(Configuration());
        var tools = new FakeTools { LastArchived = "000000010000000000000003" };

        var error = await Assert.ThrowsAsync<InstanceBundleException>(() =>
            new InstanceBackup(tools, TimeProvider.System, TextWriter.Null).RunAsync(paths!, FakeDatabase.Connection, to, new ExportOptions(_archive, TimeSpan.FromMilliseconds(700)), TestContext.Current.CancellationToken));

        Assert.Contains("did not archive " + _switched, error.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(to));
    }

    [Theory]
    [InlineData("export")]
    [InlineData("export", "--to", "x")]
    [InlineData("export", "--wal", "x")]
    [InlineData("export", "--to", "x", "--wal", "y", "--bogus", "z")]
    public async Task A_bad_export_command_line_prints_the_usage(params string[] args)
    {
        var (exit, output) = await Run(Configuration(), new FakeTools(), args);

        Assert.Equal(1, exit);
        Assert.StartsWith("usage:", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restore_of_an_export_replays_the_bundled_archive_to_the_end()
    {
        var to = Path.Combine(_root, "export");
        await Run(Configuration(), new FakeTools(), "export", "--to", to, "--wal", _archive);
        var data2 = Path.Combine(_root, "data2");

        var (exit, output) = await Run(Configuration(data2, Path.Combine(_root, "boot2")), new FakeTools(), "restore", "--from", to, "--kek", Path.Combine(_boot, "keys"));

        Assert.True(exit == 0, output);
        var conf = File.ReadAllText(Path.Combine(data2, "pg", "18", "data", "postgresql.auto.conf"));
        Assert.Contains("restore_command", conf, StringComparison.Ordinal);
        Assert.Contains("wal-restore", conf, StringComparison.Ordinal);
        Assert.DoesNotContain("recovery_target_time", conf, StringComparison.Ordinal);
        Assert.Contains("archive_mode = 'off'", conf, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(data2, "pg", "18", "data", "recovery.signal")));
        Assert.Equal("wal seven", File.ReadAllText(Path.Combine(data2, "pg", "18", "wal-restore", _switched)));
    }

    [Fact]
    public async Task Restore_with_a_target_time_and_an_own_archive_stops_at_that_time()
    {
        var to = Path.Combine(_root, "backup");
        await Run(Configuration(), new FakeTools(), "backup", "--to", to);
        var data2 = Path.Combine(_root, "data2");

        var (exit, output) = await Run(Configuration(data2, Path.Combine(_root, "boot2")), new FakeTools(), "restore", "--from", to, "--kek", Path.Combine(_boot, "keys"), "--wal", _archive, "--target-time", "2026-12-12T17:30:00Z");

        Assert.True(exit == 0, output);
        var conf = File.ReadAllText(Path.Combine(data2, "pg", "18", "data", "postgresql.auto.conf"));
        Assert.Contains("recovery_target_time = '2026-12-12 17:30:00.000000+00'", conf, StringComparison.Ordinal);
        Assert.Contains("recovery_target_action = 'promote'", conf, StringComparison.Ordinal);
        Assert.Contains(_archive, conf, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restore_refuses_a_missing_wal_folder_and_a_bad_target_time_before_writing()
    {
        var to = Path.Combine(_root, "backup");
        await Run(Configuration(), new FakeTools(), "backup", "--to", to);
        var data2 = Path.Combine(_root, "data2");
        var config = Configuration(data2, Path.Combine(_root, "boot2"));
        var keys = Path.Combine(_boot, "keys");

        var (e1, o1) = await Run(config, new FakeTools(), "restore", "--from", to, "--kek", keys, "--wal", Path.Combine(_root, "nope"));
        var (e2, o2) = await Run(config, new FakeTools(), "restore", "--from", to, "--kek", keys, "--target-time", "yesterday-ish");

        Assert.Equal(1, e1);
        Assert.Contains("--wal must name an existing", o1, StringComparison.Ordinal);
        Assert.Equal(1, e2);
        Assert.Contains("--target-time", o2, StringComparison.Ordinal);
        Assert.False(Directory.Exists(data2));
    }

    private sealed record Call(string File, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string>? Environment);

    private sealed class FakeTools : IProcessRunner
    {
        public List<Call> Calls { get; } = [];

        public string ArchiveMode { get; init; } = "on";

        public string LastArchived { get; init; } = _switched;

        public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment, CancellationToken ct)
        {
            Calls.Add(new Call(fileName, arguments, environment));
            var tool = Path.GetFileName(fileName);
            if (tool == "pg_basebackup")
            {
                var destination = arguments[arguments.ToList().IndexOf("-D") + 1];
                Directory.CreateDirectory(Path.Combine(destination, "global"));
                File.WriteAllText(Path.Combine(destination, "PG_VERSION"), "18\n");
                File.WriteAllText(Path.Combine(destination, "global", "pg_control"), "control");
            }

            if (tool == "psql")
            {
                var sql = arguments[arguments.ToList().IndexOf("-c") + 1];
                var answer = sql.StartsWith("SHOW archive_mode", StringComparison.Ordinal) ? ArchiveMode
                    : sql.Contains("pg_switch_wal", StringComparison.Ordinal) ? "0/7000028\n" + _switched
                    : LastArchived;
                return Task.FromResult(new ProcessResult(0, answer + "\n", string.Empty));
            }

            return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
        }
    }

    private sealed class FakeDatabase : IHostSubcommandDatabase
    {
        public static string Connection => "Host=127.0.0.1;Port=54399;Username=bazaar_admin;Password=drill-password;Database=postgres";

        public Task<DbDataSource> OpenCurrentAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<string> ResolveConnectionStringAsync(CancellationToken ct) => Task.FromResult(Connection);
    }
}
