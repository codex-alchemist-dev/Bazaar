using System.Diagnostics;
using Bazaar.Server.Components.Backup.Processes;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.InstanceBundle.Offsite.Tests;

public sealed class InstanceOffsiteTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-offsite-" + Guid.NewGuid().ToString("N"));

    public InstanceOffsiteTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private IConfiguration Configuration(string target = "restic_s3", string? credentials = null, params (string Key, string Value)[] more)
    {
        var values = new Dictionary<string, string?>
        {
            ["Bazaar:Backup:Offsite:Target"] = target,
            ["Bazaar:Backup:Offsite:Repository"] = Path.Combine(_root, "repo"),
            ["Bazaar:Backup:Offsite:CredentialsRef"] = credentials ?? "file:" + Credentials(),
        };
        foreach (var (key, value) in more)
        {
            values["Bazaar:Backup:Offsite:" + key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private string Credentials(string text = "RESTIC_PASSWORD=super-secret-repo-password\n")
    {
        var path = Path.Combine(_root, "creds-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, text);
        return path;
    }

    private string Bundle(bool manifest = true)
    {
        var folder = Path.Combine(_root, "bundle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "payload.txt"), "payload");
        if (manifest)
        {
            File.WriteAllText(Path.Combine(folder, "manifest.json"), "{}");
        }

        return folder;
    }

    private static async Task<(int Exit, string Output)> Run(IConfiguration configuration, IProcessRunner runner, params string[] args)
    {
        var output = new StringWriter();
        var exit = await InstanceOffsiteModule.RunAsync(args, output, configuration, runner, ct: TestContext.Current.CancellationToken);
        return (exit, output.ToString());
    }

    [Fact]
    public async Task No_target_means_nothing_leaves_the_install()
    {
        var runner = new FakeRestic();

        var (exit, output) = await Run(Configuration("none"), runner, "push", "--from", Bundle(), "--kind", "bundle");

        Assert.Equal(1, exit);
        Assert.Contains("no offsite target is configured", output, StringComparison.Ordinal);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task The_settings_store_keys_fill_what_configuration_leaves_empty()
    {
        var runner = new FakeRestic();
        var empty = new ConfigurationBuilder().Build();
        var stored = new Dictionary<string, string>
        {
            ["backup.offsite_target"] = "restic-s3",
            ["backup.offsite_repository"] = Path.Combine(_root, "repo"),
            ["backup.offsite_credentials_ref"] = "file:" + Credentials(),
        };
        var output = new StringWriter();

        var exit = await InstanceOffsiteModule.RunAsync(
            ["push", "--from", Bundle(), "--kind", "bundle"], output, empty, runner, _ => Task.FromResult<IReadOnlyDictionary<string, string>>(stored), TestContext.Current.CancellationToken);

        Assert.True(exit == 0, output.ToString());
        Assert.Contains(runner.Calls, c => c.Arguments.Contains("backup"));
    }

    [Fact]
    public async Task Configuration_wins_over_the_settings_store()
    {
        var runner = new FakeRestic();
        var stored = new Dictionary<string, string> { ["backup.offsite_target"] = "restic_s3" };
        var output = new StringWriter();

        var exit = await InstanceOffsiteModule.RunAsync(
            ["list"], output, Configuration("none"), runner, _ => Task.FromResult<IReadOnlyDictionary<string, string>>(stored), TestContext.Current.CancellationToken);

        Assert.Equal(1, exit);
        Assert.Contains("no offsite target is configured", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Push_creates_the_repository_then_uploads_with_the_tags_and_keeps_the_password_in_the_environment()
    {
        var runner = new FakeRestic();
        var folder = Bundle();

        var (exit, output) = await Run(Configuration(), runner, "push", "--from", folder, "--kind", "bundle");

        Assert.True(exit == 0, output);
        Assert.Collection(
            runner.Calls,
            probe => Assert.Contains("config", probe.Arguments),
            init => Assert.Contains("init", init.Arguments),
            backup =>
            {
                Assert.Contains("backup", backup.Arguments);
                Assert.Contains("--tag=instance-bundle", backup.Arguments);
                Assert.Contains("--tag=bazaar", backup.Arguments);
            });
        Assert.All(runner.Calls, c => Assert.Equal("super-secret-repo-password", c.Environment!["RESTIC_PASSWORD"]));
        Assert.All(runner.Calls, c => Assert.DoesNotContain(c.Arguments, a => a.Contains("super-secret", StringComparison.Ordinal)));
        Assert.DoesNotContain("super-secret", output, StringComparison.Ordinal);
        Assert.Contains("snapshot snap-1", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_existing_repository_is_not_initialised_again()
    {
        var runner = new FakeRestic { RepositoryExists = true };

        await Run(Configuration(), runner, "push", "--from", Bundle(), "--kind", "bundle");

        Assert.DoesNotContain(runner.Calls, c => c.Arguments.Contains("init"));
    }

    [Fact]
    public async Task A_bundle_push_applies_retention_when_both_numbers_are_set_and_a_wal_push_never_does()
    {
        var runner = new FakeRestic { RepositoryExists = true };
        var config = Configuration(more: [("KeepDaily", "14"), ("KeepWeekly", "4")]);

        await Run(config, runner, "push", "--from", Bundle(), "--kind", "bundle");
        var forget = Assert.Single(runner.Calls, c => c.Arguments.Contains("forget"));
        Assert.Contains("--keep-daily", forget.Arguments);
        Assert.Contains("14", forget.Arguments);
        Assert.Contains("--tag", forget.Arguments);
        Assert.Contains("instance-bundle", forget.Arguments);

        runner.Calls.Clear();
        await Run(config, runner, "push", "--from", Bundle(manifest: false), "--kind", "wal");
        Assert.DoesNotContain(runner.Calls, c => c.Arguments.Contains("forget"));
        Assert.Contains(runner.Calls, c => c.Arguments.Contains("--tag=wal-archive"));
    }

    [Fact]
    public async Task A_bundle_without_a_manifest_is_not_sent()
    {
        var runner = new FakeRestic();

        var (exit, output) = await Run(Configuration(), runner, "push", "--from", Bundle(manifest: false), "--kind", "bundle");

        Assert.Equal(1, exit);
        Assert.Contains("no manifest.json", output, StringComparison.Ordinal);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task A_credentials_reference_other_than_file_or_env_is_refused()
    {
        var (exit, output) = await Run(Configuration(credentials: "secret://bazaar/backup/offsite"), new FakeRestic(), "list");

        Assert.Equal(1, exit);
        Assert.Contains("file: or env:", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData]
    [InlineData("push")]
    [InlineData("push", "--from", "x")]
    [InlineData("pull", "--kind", "bundle")]
    [InlineData("list", "--kind", "bundle")]
    [InlineData("frobnicate")]
    public async Task A_bad_command_line_prints_the_usage(params string[] args)
    {
        var (exit, output) = await Run(Configuration(), new FakeRestic(), args);

        Assert.Equal(1, exit);
        Assert.StartsWith("usage:", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pull_of_latest_filters_by_the_kind_tag_and_refuses_a_populated_target()
    {
        var runner = new FakeRestic { RepositoryExists = true };
        var target = Path.Combine(_root, "restored");

        var (exit, output) = await Run(Configuration(), runner, "pull", "--kind", "wal", "--to", target);

        Assert.True(exit == 0, output);
        var restore = Assert.Single(runner.Calls, c => c.Arguments.Contains("restore"));
        Assert.Contains("latest", restore.Arguments);
        Assert.Contains("wal-archive", restore.Arguments);

        File.WriteAllText(Path.Combine(target, "x"), "x");
        var (exit2, output2) = await Run(Configuration(), runner, "pull", "--kind", "wal", "--to", target);
        Assert.Equal(1, exit2);
        Assert.Contains("not empty", output2, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_real_restic_run_pushes_a_bundle_and_pulls_it_back_byte_for_byte()
    {
        Assert.SkipUnless(ResticInstalled(), "restic is not installed here; the drill runs it for real.");
        var folder = Bundle();
        var system = new SystemProcessRunner();
        var config = Configuration();

        var (e1, o1) = await Run(config, system, "push", "--from", folder, "--kind", "bundle");
        var (e2, o2) = await Run(config, system, "push", "--from", folder, "--kind", "bundle");
        var (e3, o3) = await Run(config, system, "list");
        var restored = Path.Combine(_root, "restored");
        var (e4, o4) = await Run(config, system, "pull", "--kind", "bundle", "--to", restored);

        Assert.True(e1 == 0 && e2 == 0 && e3 == 0 && e4 == 0, o1 + o2 + o3 + o4);
        Assert.Equal(2, o3.Split('\n', StringSplitOptions.RemoveEmptyEntries).Count(l => l.Contains("instance-bundle", StringComparison.Ordinal)));
        var leaf = o4.Split("restored into ")[1].Trim();
        Assert.Equal("payload", File.ReadAllText(Path.Combine(leaf, "payload.txt")));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(leaf, "manifest.json")));
    }

    private static bool ResticInstalled()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("restic", "version") { RedirectStandardOutput = true, UseShellExecute = false });
            process!.WaitForExit();
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private sealed record Call(IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string>? Environment);

    private sealed class FakeRestic : IProcessRunner
    {
        public List<Call> Calls { get; } = [];

        public bool RepositoryExists { get; init; }

        public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment, CancellationToken ct)
        {
            Calls.Add(new Call(arguments, environment));
            if (arguments.Contains("cat"))
            {
                return Task.FromResult(new ProcessResult(RepositoryExists || Calls.Any(c => c.Arguments.Contains("init")) ? 0 : 10, string.Empty, string.Empty));
            }

            if (arguments.Contains("backup"))
            {
                return Task.FromResult(new ProcessResult(0, "{\"message_type\":\"summary\",\"snapshot_id\":\"snap-1\"}\n", string.Empty));
            }

            if (arguments.Contains("restore"))
            {
                Directory.CreateDirectory(arguments[arguments.ToList().IndexOf("--target") + 1]);
            }

            return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
        }
    }
}
