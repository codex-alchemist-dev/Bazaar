using Bazaar.Server.Components.Backup.Offsite;
using Bazaar.Server.Components.Backup.Processes;
using Bazaar.Server.Components.Backup.Restore;

namespace Bazaar.Server.Components.Backup.Tests;

public sealed class OffsiteAndRestoreTests
{
    [Fact]
    public async Task Restic_put_returns_snapshot_id_and_keeps_password_out_of_arguments()
    {
        var runner = new FakeProcessRunner((_, _) => new ProcessResult(0,
            "{\"message_type\":\"status\"}\n{\"message_type\":\"summary\",\"snapshot_id\":\"abc123\"}\n", string.Empty));
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.Path);
        var env = new Dictionary<string, string> { ["RESTIC_PASSWORD_FILE"] = "/secrets/restic.pw" };
        var target = new ResticBackupTarget(runner, "restic", "s3:example/bucket", env);

        var snap = await target.PutDirectoryAsync(dir.Path, ["bazaar", "base"], TestContext.Current.CancellationToken);

        Assert.Equal("abc123", snap.SnapshotId);
        var call = Assert.Single(runner.Calls);
        Assert.DoesNotContain(call.Args, a => a.Contains("secret", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("/secrets/restic.pw", call.Env!["RESTIC_PASSWORD_FILE"]);
        Assert.Contains("--tag=base", call.Args);
    }

    [Fact]
    public async Task Restic_creates_a_missing_repository_before_the_first_upload_and_leaves_an_existing_one_alone()
    {
        var created = false;
        var runner = new RepositoryAwareRunner(() => created, () => created = true);
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.Path);
        var target = new ResticBackupTarget(runner, "restic", "/repo", new Dictionary<string, string>());

        await target.PutDirectoryAsync(dir.Path, [], TestContext.Current.CancellationToken);
        await target.PutDirectoryAsync(dir.Path, [], TestContext.Current.CancellationToken);

        Assert.Equal(1, runner.Inits);
        Assert.Equal(2, runner.Backups);
    }

    [Fact]
    public async Task Restic_does_not_initialise_over_a_repository_that_cannot_be_opened()
    {
        var runner = new RepositoryAwareRunner(() => false, () => { }, initFails: true);
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.Path);
        var target = new ResticBackupTarget(runner, "restic", "/repo", new Dictionary<string, string>());

        var ex = await Assert.ThrowsAsync<ProcessFailedException>(() => target.PutDirectoryAsync(dir.Path, [], TestContext.Current.CancellationToken));

        Assert.Contains("restic init", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, runner.Backups);
    }

    [Fact]
    public async Task Restic_restore_refuses_a_populated_target_and_names_the_restored_folder()
    {
        var runner = new FakeProcessRunner((_, args) =>
        {
            Directory.CreateDirectory(Path.Combine(args[args.ToList().IndexOf("--target") + 1], "tmp", "bundle"));
            return new ProcessResult(0, string.Empty, string.Empty);
        });
        using var dir = new TempDir();
        var target = new ResticBackupTarget(runner, "restic", "/repo", new Dictionary<string, string>());
        var into = Path.Combine(dir.Path, "restored");

        var leaf = await target.RestoreSnapshotAsync("latest", "instance-bundle", into, TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(into, "tmp", "bundle"), leaf);
        Assert.Contains("--tag", Assert.Single(runner.Calls).Args);
        await Assert.ThrowsAsync<IOException>(() => target.RestoreSnapshotAsync("latest", null, into, TestContext.Current.CancellationToken));
    }

    private sealed class RepositoryAwareRunner(Func<bool> exists, Action create, bool initFails = false) : IProcessRunner
    {
        public int Inits { get; private set; }

        public int Backups { get; private set; }

        public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment, CancellationToken ct)
        {
            if (arguments.Contains("cat"))
                return Task.FromResult(new ProcessResult(exists() ? 0 : 10, string.Empty, string.Empty));
            if (arguments.Contains("init"))
            {
                Inits++;
                if (initFails)
                    return Task.FromResult(new ProcessResult(1, string.Empty, "wrong password"));
                create();
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            }

            Backups++;
            return Task.FromResult(new ProcessResult(0, "{\"snapshot_id\":\"s1\"}\n", string.Empty));
        }
    }

    [Fact]
    public async Task Restic_failure_is_an_error_naming_the_tool_only()
    {
        var runner = new FakeProcessRunner((_, _) => new ProcessResult(3, string.Empty, "repository locked"));
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.Path);
        var target = new ResticBackupTarget(runner, "restic", "r", new Dictionary<string, string>());

        var ex = await Assert.ThrowsAsync<ProcessFailedException>(() => target.PutDirectoryAsync(dir.Path, [], TestContext.Current.CancellationToken));
        Assert.Contains("restic backup", ex.Message);
    }

    [Fact]
    public async Task Restic_list_orders_newest_first()
    {
        var json = "[{\"id\":\"a\",\"time\":\"2026-10-01T00:00:00Z\",\"tags\":[]},{\"id\":\"b\",\"time\":\"2026-10-05T00:00:00Z\",\"tags\":[\"x\"]}]";
        var target = new ResticBackupTarget(new FakeProcessRunner((_, _) => new ProcessResult(0, json, string.Empty)), "restic", "r", new Dictionary<string, string>());

        var list = await target.ListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["b", "a"], list.Select(s => s.SnapshotId));
    }

    [Fact]
    public async Task Restore_refuses_a_non_empty_target()
    {
        using var dir = new TempDir();
        var set = Path.Combine(dir.Path, "set");
        Directory.CreateDirectory(set);
        File.WriteAllText(Path.Combine(set, "PG_VERSION"), "16\n");
        var target = Path.Combine(dir.Path, "data");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "keep-me"), "x");

        await Assert.ThrowsAsync<RestoreTargetNotEmptyException>(() => RestoreRunner.RunAsync(
            new RestoreRequest(set, target, 16, null, null, BaseOnly: true), TestContext.Current.CancellationToken));
        Assert.True(File.Exists(Path.Combine(target, "keep-me")));
    }

    [Fact]
    public async Task Restore_refuses_a_schema_mismatch()
    {
        using var dir = new TempDir();
        var set = Path.Combine(dir.Path, "set");
        Directory.CreateDirectory(set);
        File.WriteAllText(Path.Combine(set, "PG_VERSION"), "16\n");

        await Assert.ThrowsAsync<RestoreSchemaMismatchException>(() => RestoreRunner.RunAsync(
            new RestoreRequest(set, Path.Combine(dir.Path, "data"), 18, null, null, BaseOnly: true), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Point_in_time_restore_writes_quoted_recovery_settings()
    {
        using var dir = new TempDir();
        var set = Path.Combine(dir.Path, "set");
        Directory.CreateDirectory(Path.Combine(set, "global"));
        File.WriteAllText(Path.Combine(set, "PG_VERSION"), "16\n");
        File.WriteAllText(Path.Combine(set, "global", "pg_control"), "ctl");
        File.WriteAllText(Path.Combine(set, "bazaar-backup-set.json"), "{}");
        var data = Path.Combine(dir.Path, "data");

        var result = await RestoreRunner.RunAsync(new RestoreRequest(
            set, data, 16, new DateTimeOffset(2026, 10, 30, 12, 0, 0, TimeSpan.Zero), "cp /archive/%f '%p'"), TestContext.Current.CancellationToken);

        Assert.True(result.PointInTime);
        Assert.Equal(2, result.FilesCopied);
        Assert.True(File.Exists(Path.Combine(data, "global", "pg_control")));
        Assert.False(File.Exists(Path.Combine(data, "bazaar-backup-set.json")));
        Assert.True(File.Exists(Path.Combine(data, "recovery.signal")));
        var conf = File.ReadAllText(Path.Combine(data, "postgresql.auto.conf"));
        Assert.Contains("restore_command = 'cp /archive/%f ''%p'''", conf);
        Assert.Contains("recovery_target_time = '2026-10-30 12:00:00.000000+00'", conf);
    }

    [Fact]
    public async Task Recover_to_the_end_writes_a_restore_command_and_no_target_time()
    {
        using var dir = new TempDir();
        var set = Path.Combine(dir.Path, "set");
        Directory.CreateDirectory(set);
        File.WriteAllText(Path.Combine(set, "PG_VERSION"), "18\n");
        var data = Path.Combine(dir.Path, "data");

        var result = await RestoreRunner.RunAsync(new RestoreRequest(set, data, 18, null, "cp /archive/%f \"%p\"", RecoverToEnd: true), TestContext.Current.CancellationToken);

        Assert.True(result.PointInTime);
        var conf = File.ReadAllText(Path.Combine(data, "postgresql.auto.conf"));
        Assert.Contains("restore_command", conf, StringComparison.Ordinal);
        Assert.DoesNotContain("recovery_target", conf, StringComparison.Ordinal);
        Assert.Contains("archive_mode = 'off'", conf, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(data, "recovery.signal")));
    }

    [Fact]
    public async Task Recover_to_the_end_needs_a_restore_command_and_excludes_a_target_time()
    {
        using var dir = new TempDir();
        var set = Path.Combine(dir.Path, "set");
        Directory.CreateDirectory(set);
        File.WriteAllText(Path.Combine(set, "PG_VERSION"), "18\n");

        await Assert.ThrowsAsync<ArgumentException>(() => RestoreRunner.RunAsync(
            new RestoreRequest(set, Path.Combine(dir.Path, "d1"), 18, null, null, RecoverToEnd: true), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => RestoreRunner.RunAsync(
            new RestoreRequest(set, Path.Combine(dir.Path, "d2"), 18, DateTimeOffset.UtcNow, "cp a b", RecoverToEnd: true), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Empty_folders_of_the_base_set_are_restored_because_postgres_refuses_to_start_without_them()
    {
        using var dir = new TempDir();
        var set = Path.Combine(dir.Path, "set");
        Directory.CreateDirectory(Path.Combine(set, "pg_notify"));
        Directory.CreateDirectory(Path.Combine(set, "pg_replslot"));
        Directory.CreateDirectory(Path.Combine(set, "pg_tblspc"));
        File.WriteAllText(Path.Combine(set, "PG_VERSION"), "18\n");
        var data = Path.Combine(dir.Path, "data");

        await RestoreRunner.RunAsync(new RestoreRequest(set, data, 18, null, null, BaseOnly: true), TestContext.Current.CancellationToken);

        Assert.True(Directory.Exists(Path.Combine(data, "pg_notify")));
        Assert.True(Directory.Exists(Path.Combine(data, "pg_replslot")));
        Assert.True(Directory.Exists(Path.Combine(data, "pg_tblspc")));
    }

    [Fact]
    public async Task Point_in_time_without_restore_command_is_refused()
    {
        using var dir = new TempDir();
        var set = Path.Combine(dir.Path, "set");
        Directory.CreateDirectory(set);
        File.WriteAllText(Path.Combine(set, "PG_VERSION"), "16\n");

        await Assert.ThrowsAsync<ArgumentException>(() => RestoreRunner.RunAsync(
            new RestoreRequest(set, Path.Combine(dir.Path, "data"), 16, DateTimeOffset.UtcNow, null), TestContext.Current.CancellationToken));
    }
}
