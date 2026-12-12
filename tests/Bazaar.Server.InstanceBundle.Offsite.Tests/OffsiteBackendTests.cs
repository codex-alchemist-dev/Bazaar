using System.Diagnostics;
using Bazaar.Server.Components.Backup.Offsite;
using Bazaar.Server.Components.Backup.Processes;
using Cdax.Backup;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.InstanceBundle.Offsite.Tests;

/// <summary>Doc 33, "Offsite backends [PROPOSED]": S3-compatible and B2 repository rules, credential checks and WAL retention.</summary>
public sealed class OffsiteBackendTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-offsite-be-" + Guid.NewGuid().ToString("N"));

    public OffsiteBackendTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("s3:https://s3.eu-west-1.amazonaws.com/bucket/bazaar")]
    [InlineData("s3:s3.amazonaws.com/bucket")]
    [InlineData("s3:http://127.0.0.1:9000/bucket/inst")]
    [InlineData("s3:http://localhost:9000/bucket/inst")]
    [InlineData("s3:http://[::1]:9000/bucket/inst")]
    public void Good_s3_repositories_pass(string repository) =>
        OffsiteRepositoryRules.ValidateRepository(OffsiteTargetKind.ResticS3, repository);

    [Theory]
    [InlineData("bucket/path")]
    [InlineData("s3:")]
    [InlineData("s3:host-only")]
    [InlineData("s3:https://host/")]
    [InlineData("s3:http://objects.example.org/bucket")]
    [InlineData("s3:https://AKIA:secret@host/bucket")]
    [InlineData("b2:bucket:path")]
    public void Bad_s3_repositories_are_refused_without_echoing_the_value(string repository)
    {
        var ex = Assert.Throws<FormatException>(() => OffsiteRepositoryRules.ValidateRepository(OffsiteTargetKind.ResticS3, repository));
        Assert.DoesNotContain("AKIA", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("b2:my-bucket:bazaar/inst")]
    [InlineData("b2:b2bucket:x")]
    public void Good_b2_repositories_pass(string repository) =>
        OffsiteRepositoryRules.ValidateRepository(OffsiteTargetKind.ResticB2, repository);

    [Theory]
    [InlineData("my-bucket/path")]
    [InlineData("b2:nobucketpath")]
    [InlineData("b2::path")]
    [InlineData("b2:bad_bucket!:path")]
    [InlineData("s3:https://host/bucket")]
    public void Bad_b2_repositories_are_refused(string repository) =>
        Assert.Throws<FormatException>(() => OffsiteRepositoryRules.ValidateRepository(OffsiteTargetKind.ResticB2, repository));

    [Fact]
    public void A_local_repository_stands_in_for_either_backend()
    {
        var local = Path.Combine(_root, "repo");
        OffsiteRepositoryRules.ValidateRepository(OffsiteTargetKind.ResticS3, local);
        OffsiteRepositoryRules.ValidateRepository(OffsiteTargetKind.ResticB2, "local:" + local);
        OffsiteRepositoryRules.ValidateCredentials(OffsiteTargetKind.ResticS3, local, new Dictionary<string, string> { ["RESTIC_PASSWORD"] = "p" });
    }

    [Fact]
    public void Credentials_need_the_password_and_the_backends_key_pair()
    {
        const string s3 = "s3:https://host/bucket";
        const string b2 = "b2:bucket:path";
        var password = new Dictionary<string, string> { ["RESTIC_PASSWORD"] = "p" };
        Assert.Throws<FormatException>(() => OffsiteRepositoryRules.ValidateCredentials(OffsiteTargetKind.ResticS3, s3, new Dictionary<string, string>()));
        Assert.Throws<FormatException>(() => OffsiteRepositoryRules.ValidateCredentials(OffsiteTargetKind.ResticS3, s3, password));
        Assert.Throws<FormatException>(() => OffsiteRepositoryRules.ValidateCredentials(OffsiteTargetKind.ResticB2, b2, password));
        // The wrong backend's keys do not count.
        Assert.Throws<FormatException>(() => OffsiteRepositoryRules.ValidateCredentials(
            OffsiteTargetKind.ResticB2, b2, new Dictionary<string, string> { ["RESTIC_PASSWORD_FILE"] = "/x", ["AWS_ACCESS_KEY_ID"] = "a", ["AWS_SECRET_ACCESS_KEY"] = "b" }));

        OffsiteRepositoryRules.ValidateCredentials(OffsiteTargetKind.ResticS3, s3, new Dictionary<string, string> { ["RESTIC_PASSWORD"] = "p", ["AWS_ACCESS_KEY_ID"] = "a", ["AWS_SECRET_ACCESS_KEY"] = "b" });
        OffsiteRepositoryRules.ValidateCredentials(OffsiteTargetKind.ResticB2, b2, new Dictionary<string, string> { ["RESTIC_PASSWORD_FILE"] = "/x", ["B2_ACCOUNT_ID"] = "a", ["B2_ACCOUNT_KEY"] = "b" });
    }

    [Fact]
    public async Task The_provider_refuses_a_repository_of_the_wrong_backend_before_running_anything()
    {
        var runner = new Recorder();
        var provider = new ResticBackupTargetProvider(OffsiteTargetKind.ResticB2, runner);

        await Assert.ThrowsAsync<FormatException>(() => provider.CreateAsync(
            new BackupOffsiteSettings(OffsiteTargetKind.ResticB2, "restic", "s3:https://host/bucket"), new Creds(string.Empty), TestContext.Current.CancellationToken));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task The_provider_passes_the_b2_keys_to_restic_through_the_environment_only()
    {
        var runner = new Recorder();
        var provider = new ResticBackupTargetProvider(OffsiteTargetKind.ResticB2, runner);
        var target = (ResticBackupTarget)await provider.CreateAsync(
            new BackupOffsiteSettings(OffsiteTargetKind.ResticB2, "restic", "b2:bucket:inst", "file:/unused"),
            new Creds("RESTIC_PASSWORD=pw\nB2_ACCOUNT_ID=id-1\nB2_ACCOUNT_KEY=key-1\n"),
            TestContext.Current.CancellationToken);

        await target.ListAsync(TestContext.Current.CancellationToken);

        var call = Assert.Single(runner.Calls);
        Assert.Equal("id-1", call.Environment!["B2_ACCOUNT_ID"]);
        Assert.Equal("key-1", call.Environment["B2_ACCOUNT_KEY"]);
        Assert.Contains("b2:bucket:inst", call.Arguments);
        Assert.DoesNotContain(call.Arguments, a => a.Contains("key-1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_wal_push_keeps_only_the_newest_snapshots_when_wal_keep_last_is_set()
    {
        var runner = new Recorder();
        var config = Config(("WalKeepLast", "2"));
        var folder = Directory.CreateDirectory(Path.Combine(_root, "wal")).FullName;
        File.WriteAllText(Path.Combine(folder, "000000010000000000000001"), "x");

        var output = new StringWriter();
        var exit = await InstanceOffsiteModule.RunAsync(["push", "--from", folder, "--kind", "wal"], output, config, runner, TestContext.Current.CancellationToken);

        Assert.True(exit == 0, output.ToString());
        var forget = Assert.Single(runner.Calls, c => c.Arguments.Contains("forget"));
        Assert.Equal(["--tag", "wal-archive", "--keep-last", "2", "--prune"], forget.Arguments.SkipWhile(a => a != "--tag"));
        Assert.DoesNotContain("--keep-daily", forget.Arguments);
    }

    [Fact]
    public async Task A_wal_keep_last_of_zero_is_ignored_so_the_archive_is_never_emptied()
    {
        var runner = new Recorder();
        var folder = Directory.CreateDirectory(Path.Combine(_root, "wal")).FullName;

        var exit = await InstanceOffsiteModule.RunAsync(["push", "--from", folder, "--kind", "wal"], new StringWriter(), Config(("WalKeepLast", "0")), runner, TestContext.Current.CancellationToken);

        Assert.Equal(0, exit);
        Assert.DoesNotContain(runner.Calls, c => c.Arguments.Contains("forget"));
    }

    [Fact]
    public async Task A_bad_repository_is_one_safe_line_not_a_crash()
    {
        var output = new StringWriter();
        var values = new Dictionary<string, string?>
        {
            ["Bazaar:Backup:Offsite:Target"] = "restic_b2",
            ["Bazaar:Backup:Offsite:Repository"] = "not-a-b2-repository",
        };
        var exit = await InstanceOffsiteModule.RunAsync(["list"], output, new ConfigurationBuilder().AddInMemoryCollection(values).Build(), new Recorder(), TestContext.Current.CancellationToken);

        Assert.Equal(1, exit);
        Assert.Contains("must start with b2:", output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A real restic run against an S3-compatible endpoint. It runs when <c>BAZAAR_TEST_S3_ENDPOINT</c> (for example <c>http://127.0.0.1:9000</c>) and
    /// <c>BAZAAR_TEST_S3_BUCKET</c> name an existing bucket on a loopback MinIO or any S3 stub, with <c>BAZAAR_TEST_S3_KEY</c> and <c>BAZAAR_TEST_S3_SECRET</c>.
    /// Otherwise it skips; the backup drill script starts a stub and sets them.
    /// </summary>
    [Fact]
    public async Task A_real_restic_run_against_an_s3_endpoint_round_trips_and_applies_wal_retention()
    {
        var endpoint = Environment.GetEnvironmentVariable("BAZAAR_TEST_S3_ENDPOINT");
        var bucket = Environment.GetEnvironmentVariable("BAZAAR_TEST_S3_BUCKET");
        var key = Environment.GetEnvironmentVariable("BAZAAR_TEST_S3_KEY");
        var secret = Environment.GetEnvironmentVariable("BAZAAR_TEST_S3_SECRET");
        Assert.SkipUnless(endpoint is not null && bucket is not null && key is not null && secret is not null && ResticInstalled(), "no S3 endpoint or no restic here.");

        var credentials = Path.Combine(_root, "creds");
        await File.WriteAllTextAsync(credentials, $"RESTIC_PASSWORD=pw-{Guid.NewGuid():N}\nAWS_ACCESS_KEY_ID={key}\nAWS_SECRET_ACCESS_KEY={secret}\nAWS_DEFAULT_REGION=us-east-1\n", TestContext.Current.CancellationToken);
        var config = Config(
            ("Target", "restic_s3"),
            ("Repository", $"s3:{endpoint}/{bucket}/offsite-{Guid.NewGuid():N}"),
            ("CredentialsRef", "file:" + credentials),
            ("WalKeepLast", "1"));
        var system = new SystemProcessRunner();

        var bundle = Directory.CreateDirectory(Path.Combine(_root, "bundle")).FullName;
        await File.WriteAllTextAsync(Path.Combine(bundle, "manifest.json"), "{}", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(bundle, "payload.txt"), "payload", TestContext.Current.CancellationToken);
        var wal = Directory.CreateDirectory(Path.Combine(_root, "wal")).FullName;
        await File.WriteAllTextAsync(Path.Combine(wal, "000000010000000000000001"), "seg1", TestContext.Current.CancellationToken);

        async Task<(int Exit, string Output)> Run(params string[] args)
        {
            var output = new StringWriter();
            return (await InstanceOffsiteModule.RunAsync(args, output, config, system, TestContext.Current.CancellationToken), output.ToString());
        }

        var r1 = await Run("push", "--from", bundle, "--kind", "bundle");
        var r2 = await Run("push", "--from", wal, "--kind", "wal");
        await File.WriteAllTextAsync(Path.Combine(wal, "000000010000000000000002"), "seg2", TestContext.Current.CancellationToken);
        var r3 = await Run("push", "--from", wal, "--kind", "wal");
        var list = await Run("list");
        var restored = Path.Combine(_root, "restored");
        var pull = await Run("pull", "--kind", "wal", "--to", restored);

        Assert.True(r1.Exit == 0 && r2.Exit == 0 && r3.Exit == 0 && list.Exit == 0 && pull.Exit == 0, r1.Output + r2.Output + r3.Output + list.Output + pull.Output);
        Assert.Equal(1, list.Output.Split('\n').Count(l => l.Contains("wal-archive", StringComparison.Ordinal)));
        Assert.Equal(1, list.Output.Split('\n').Count(l => l.Contains("instance-bundle", StringComparison.Ordinal)));
        var leaf = pull.Output.Split("restored into ")[1].Trim();
        Assert.Equal("seg1", File.ReadAllText(Path.Combine(leaf, "000000010000000000000001")));
        Assert.Equal("seg2", File.ReadAllText(Path.Combine(leaf, "000000010000000000000002")));
        Assert.DoesNotContain(secret!, r1.Output + r2.Output + r3.Output + list.Output + pull.Output, StringComparison.Ordinal);
    }

    private IConfiguration Config(params (string Key, string Value)[] more)
    {
        var values = new Dictionary<string, string?>
        {
            ["Bazaar:Backup:Offsite:Target"] = "restic_s3",
            ["Bazaar:Backup:Offsite:Repository"] = Path.Combine(_root, "repo"),
        };
        foreach (var (key, value) in more)
        {
            values["Bazaar:Backup:Offsite:" + key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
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

    private sealed class Creds(string text) : IOffsiteCredentialSource
    {
        public Task<string> ReadAsync(string reference, CancellationToken ct) => Task.FromResult(text);
    }

    private sealed class Recorder : IProcessRunner
    {
        public List<Call> Calls { get; } = [];

        public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment, CancellationToken ct)
        {
            Calls.Add(new Call(arguments, environment));
            if (arguments.Contains("backup"))
            {
                return Task.FromResult(new ProcessResult(0, "{\"snapshot_id\":\"snap-1\"}\n", string.Empty));
            }

            return Task.FromResult(new ProcessResult(0, arguments.Contains("snapshots") ? "[]" : string.Empty, string.Empty));
        }
    }
}
