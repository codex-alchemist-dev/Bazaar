using System.Data.Common;
using System.Text.Json;
using Bazaar.Components.ManagedPostgres.Bundle;
using Bazaar.Host.Subcommands;
using Bazaar.Server.Components.Backup.Processes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.InstanceBundle.Tests;

public sealed class InstanceBundleTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-instance-bundle-" + Guid.NewGuid().ToString("N"));
    private readonly string _data;
    private readonly string _boot;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 10, 3, 0, 0, TimeSpan.Zero));

    public InstanceBundleTests()
    {
        _data = Path.Combine(_root, "data");
        _boot = Path.Combine(_root, "boot");
        Directory.CreateDirectory(Path.Combine(_data, "config"));
        Directory.CreateDirectory(Path.Combine(_data, "secrets"));
        Directory.CreateDirectory(Path.Combine(_data, "logs"));
        Directory.CreateDirectory(Path.Combine(_data, "pg", "18", "data"));
        Directory.CreateDirectory(Path.Combine(_boot, "keys"));
        Directory.CreateDirectory(Path.Combine(_boot, "volume"));
        File.WriteAllText(Path.Combine(_data, "config", "custody.json"), "{\"custody\":true}");
        File.WriteAllText(Path.Combine(_data, "secrets", "managed-postgres-superuser.sealed"), "sealed-ciphertext");
        File.WriteAllText(Path.Combine(_data, "logs", "host.log"), "log noise");
        File.WriteAllText(Path.Combine(_data, ".bazaar-volume"), "{\"postgresSystemIdentifier\":\"7717483504469162228\"}");
        File.WriteAllText(Path.Combine(_boot, "keys", "kek.bin"), "TOP-SECRET-KEK");
        File.WriteAllText(Path.Combine(_boot, "volume", "descriptor.json"), "{\"wrapped\":true}");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private IConfiguration Configuration(string mode = "Managed", string? data = null, string? boot = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Database:Mode"] = mode,
            ["Bazaar:Database:BundleRoot"] = Path.Combine(_root, "pgbundle"),
            ["Bazaar:Database:Port"] = "54399",
            ["Bazaar:Host:DataRoot"] = data ?? _data,
            ["Bazaar:Host:BootRoot"] = boot ?? _boot,
        }).Build();

    private async Task<(int Exit, string Output)> Run(IConfiguration configuration, FakeProcesses processes, params string[] args)
    {
        var output = new StringWriter();
        var exit = await InstanceBundleModule.RunAsync(args, output, configuration, new FakeDatabase(), processes, _time);
        return (exit, output.ToString());
    }

    [Fact]
    public void Paths_follow_the_managed_postgres_layout()
    {
        var (paths, refusal) = InstancePaths.Resolve(Configuration());
        var layout = new BundleLayout(Path.Combine(_root, "pgbundle"), _data).Resolve(18);

        Assert.Null(refusal);
        Assert.Equal(layout.Bin, paths!.PgBin);
        Assert.Equal(layout.DataDirectory, paths.PgData);
    }

    [Fact]
    public async Task An_external_database_is_refused_with_one_line()
    {
        var (exit, output) = await Run(Configuration("External"), new FakeProcesses(), "backup", "--to", Path.Combine(_root, "out"));

        Assert.Equal(1, exit);
        Assert.Contains("Managed mode is off", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData]
    [InlineData("backup")]
    [InlineData("backup", "--to")]
    [InlineData("restore", "--from", "x")]
    [InlineData("restore", "--kek", "x")]
    [InlineData("frobnicate")]
    public async Task A_bad_command_line_prints_the_usage(params string[] args)
    {
        var (exit, output) = await Run(Configuration(), new FakeProcesses(), args);

        Assert.Equal(1, exit);
        Assert.StartsWith("usage:", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Backup_writes_a_manifest_last_and_never_the_kek()
    {
        var processes = new FakeProcesses();
        var to = Path.Combine(_root, "out");

        var (exit, output) = await Run(Configuration(), processes, "backup", "--to", to);

        Assert.True(exit == 0, output);
        var manifest = ReadManifest(to);
        Assert.Equal(1, manifest.FormatVersion);
        Assert.Equal(18, manifest.PostgresMajor);
        Assert.Equal("7717483504469162228", manifest.SystemIdentifier);
        Assert.Equal(_time.GetUtcNow(), manifest.CreatedAt);
        var paths = manifest.Files.Select(f => f.Path).ToList();
        Assert.Contains("pg/PG_VERSION", paths);
        Assert.Contains("data/config/custody.json", paths);
        Assert.Contains("data/secrets/managed-postgres-superuser.sealed", paths);
        Assert.Contains("data/.bazaar-volume", paths);
        Assert.Contains("boot/volume/descriptor.json", paths);
        Assert.DoesNotContain(paths, p => p.Contains("kek.bin", StringComparison.Ordinal));
        Assert.DoesNotContain(paths, p => p.StartsWith("data/logs/", StringComparison.Ordinal));
        Assert.DoesNotContain(paths, p => p.StartsWith("data/pg/", StringComparison.Ordinal));
        Assert.DoesNotContain("TOP-SECRET-KEK", string.Concat(Directory.EnumerateFiles(to, "*", SearchOption.AllDirectories).Select(File.ReadAllText)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Backup_passes_the_password_by_environment_and_never_in_an_argument()
    {
        var processes = new FakeProcesses();

        await Run(Configuration(), processes, "backup", "--to", Path.Combine(_root, "out"));

        var basebackup = Assert.Single(processes.Calls, c => Path.GetFileName(c.File) == "pg_basebackup");
        Assert.Equal("drill-password", basebackup.Environment!["PGPASSWORD"]);
        Assert.DoesNotContain(basebackup.Arguments, a => a.Contains("drill-password", StringComparison.Ordinal));
        Assert.Contains("--no-password", basebackup.Arguments);
        Assert.Contains(processes.Calls, c => Path.GetFileName(c.File) == "pg_verifybackup");
    }

    [Fact]
    public async Task Backup_refuses_an_existing_target_and_a_target_inside_the_data_root()
    {
        var existing = Path.Combine(_root, "existing");
        Directory.CreateDirectory(existing);

        var (e1, o1) = await Run(Configuration(), new FakeProcesses(), "backup", "--to", existing);
        var (e2, o2) = await Run(Configuration(), new FakeProcesses(), "backup", "--to", Path.Combine(_data, "bundle"));

        Assert.Equal(1, e1);
        Assert.Contains("already exists", o1, StringComparison.Ordinal);
        Assert.Equal(1, e2);
        Assert.Contains("outside the data root", o2, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_base_backup_leaves_no_folder_behind()
    {
        var to = Path.Combine(_root, "out");

        var (exit, _) = await Run(Configuration(), new FakeProcesses { FailBaseBackup = true }, "backup", "--to", to);

        Assert.Equal(1, exit);
        Assert.False(Directory.Exists(to));
    }

    [Fact]
    public async Task Restore_brings_back_every_file_and_installs_the_escrowed_kek()
    {
        var to = Path.Combine(_root, "out");
        await Run(Configuration(), new FakeProcesses(), "backup", "--to", to);
        var escrow = Path.Combine(_root, "escrow");
        Directory.CreateDirectory(escrow);
        File.WriteAllText(Path.Combine(escrow, "kek.bin"), "TOP-SECRET-KEK");
        var data2 = Path.Combine(_root, "data2");
        var boot2 = Path.Combine(_root, "boot2");

        var (exit, output) = await Run(Configuration(data: data2, boot: boot2), new FakeProcesses(), "restore", "--from", to, "--kek", escrow);

        Assert.True(exit == 0, output);
        Assert.Equal("sealed-ciphertext", File.ReadAllText(Path.Combine(data2, "secrets", "managed-postgres-superuser.sealed")));
        Assert.Equal("{\"custody\":true}", File.ReadAllText(Path.Combine(data2, "config", "custody.json")));
        Assert.Equal("{\"wrapped\":true}", File.ReadAllText(Path.Combine(boot2, "volume", "descriptor.json")));
        Assert.Equal("TOP-SECRET-KEK", File.ReadAllText(Path.Combine(boot2, "keys", "kek.bin")));
        Assert.True(File.Exists(Path.Combine(data2, "pg", "18", "data", "PG_VERSION")));
        Assert.False(File.Exists(Path.Combine(data2, "pg", "18", "data", "recovery.signal")));
        var log = Assert.Single(Directory.EnumerateFiles(Path.Combine(data2, "logs"), "restore-*.jsonl"));
        Assert.DoesNotContain("TOP-SECRET-KEK", File.ReadAllText(log), StringComparison.Ordinal);
        Assert.DoesNotContain(data2, File.ReadAllText(log), StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.Combine(data2, "pg", "18", "data")));
        }
    }

    [Fact]
    public async Task Restore_refuses_a_populated_target_and_changes_nothing()
    {
        var to = Path.Combine(_root, "out");
        await Run(Configuration(), new FakeProcesses(), "backup", "--to", to);
        var before = File.ReadAllText(Path.Combine(_data, "secrets", "managed-postgres-superuser.sealed"));

        var (exit, output) = await Run(Configuration(), new FakeProcesses(), "restore", "--from", to, "--kek", Path.Combine(_boot, "keys"));

        Assert.Equal(1, exit);
        Assert.Contains("not empty", output, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Path.Combine(_data, "secrets", "managed-postgres-superuser.sealed")));
    }

    [Fact]
    public async Task Restore_refuses_a_tampered_missing_or_extra_file_before_writing()
    {
        var to = Path.Combine(_root, "out");
        await Run(Configuration(), new FakeProcesses(), "backup", "--to", to);
        var escrow = Path.Combine(_boot, "keys");

        foreach (var damage in new Action[]
        {
            () => File.AppendAllText(Path.Combine(to, "data", "config", "custody.json"), "x"),
            () => File.Delete(Path.Combine(to, "data", "secrets", "managed-postgres-superuser.sealed")),
            () => File.WriteAllText(Path.Combine(to, "data", "extra.txt"), "planted"),
        })
        {
            damage();
            var data2 = Path.Combine(_root, "data-" + Guid.NewGuid().ToString("N"));
            var (exit, output) = await Run(Configuration(data: data2, boot: Path.Combine(data2, "boot")), new FakeProcesses(), "restore", "--from", to, "--kek", escrow);

            Assert.Equal(1, exit);
            Assert.Contains("Nothing was restored", output, StringComparison.Ordinal);
            Assert.False(Directory.Exists(data2));
            await Run(Configuration(), new FakeProcesses(), "backup", "--to", to + "-again");
            Directory.Delete(to, recursive: true);
            Directory.Move(to + "-again", to);
        }
    }

    [Fact]
    public async Task Restore_refuses_a_folder_without_a_manifest_and_a_different_major()
    {
        var empty = Path.Combine(_root, "not-a-bundle");
        Directory.CreateDirectory(empty);
        var escrow = Path.Combine(_boot, "keys");
        var (e1, o1) = await Run(Configuration(data: Path.Combine(_root, "d1"), boot: Path.Combine(_root, "b1")), new FakeProcesses(), "restore", "--from", empty, "--kek", escrow);

        var to = Path.Combine(_root, "out");
        await Run(Configuration(), new FakeProcesses(), "backup", "--to", to);
        var config = Configuration(data: Path.Combine(_root, "d2"), boot: Path.Combine(_root, "b2"));
        config["Bazaar:Database:Major"] = "19";
        var (e2, o2) = await Run(config, new FakeProcesses(), "restore", "--from", to, "--kek", escrow);

        Assert.Equal(1, e1);
        Assert.Contains("no manifest.json", o1, StringComparison.Ordinal);
        Assert.Equal(1, e2);
        Assert.Contains("PostgreSQL 18", o2, StringComparison.Ordinal);
    }

    private static InstanceBundleManifest ReadManifest(string folder) =>
        JsonSerializer.Deserialize(File.ReadAllBytes(Path.Combine(folder, "manifest.json")), InstanceBundleJsonContext.Default.InstanceBundleManifest)!;

    private sealed record Call(string File, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string>? Environment);

    private sealed class FakeProcesses : IProcessRunner
    {
        public List<Call> Calls { get; } = [];

        public bool FailBaseBackup { get; init; }

        public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment, CancellationToken ct)
        {
            Calls.Add(new Call(fileName, arguments, environment));
            var tool = Path.GetFileName(fileName);
            if (tool == "pg_basebackup")
            {
                if (FailBaseBackup)
                {
                    return Task.FromResult(new ProcessResult(1, string.Empty, "boom"));
                }

                var destination = arguments[arguments.ToList().IndexOf("-D") + 1];
                Directory.CreateDirectory(Path.Combine(destination, "global"));
                File.WriteAllText(Path.Combine(destination, "PG_VERSION"), "18\n");
                File.WriteAllText(Path.Combine(destination, "global", "pg_control"), "control");
            }

            return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
        }
    }

    private sealed class FakeDatabase : IHostSubcommandDatabase
    {
        public Task<DbDataSource> OpenCurrentAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<string> ResolveConnectionStringAsync(CancellationToken ct) =>
            Task.FromResult("Host=127.0.0.1;Port=54399;Username=bazaar_admin;Password=drill-password;Database=postgres");
    }
}
